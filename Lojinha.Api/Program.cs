using System.Text;
using System.Threading.RateLimiting;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Lojinha.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("AuthDatabase")
    ?? throw new InvalidOperationException(
        "Missing configuration: ConnectionStrings:AuthDatabase. Configure it using .NET user-secrets or ConnectionStrings__AuthDatabase.");
var jwtIssuer = builder.Configuration["Auth:Jwt:Issuer"] ?? "Lojinha.Api";
var jwtAudience = builder.Configuration["Auth:Jwt:Audience"] ?? "Lojinha.Front";
var signingKey = builder.Configuration["Auth:Jwt:SigningKey"]
    ?? throw new InvalidOperationException(
        "Missing configuration: Auth:Jwt:SigningKey. Configure it using .NET user-secrets or Auth__Jwt__SigningKey.");
var signingKeyBytes = Encoding.UTF8.GetBytes(signingKey);
if (signingKeyBytes.Length < 32)
{
    throw new InvalidOperationException("Auth:Jwt:SigningKey must contain at least 32 UTF-8 bytes.");
}

// Falha ao iniciar, e não no primeiro envio de imagem, se o Storage não estiver configurado.
ProductImageStorage.Required(builder.Configuration, "Supabase:Url");
ProductImageStorage.Required(builder.Configuration, "Supabase:SecretKey");

builder.Services.AddControllers();
builder.Services.AddDbContext<AuthDbContext>(options => options.UseNpgsql(connectionString));
builder.Services
    .AddIdentityCore<TenantUser>(options =>
    {
        options.User.RequireUniqueEmail = false;
        options.User.AllowedUserNameCharacters += ":";
        options.Password.RequiredLength = 8;
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
    })
    .AddSignInManager()
    .AddEntityFrameworkStores<AuthDbContext>();
builder.Services.AddSingleton(new JwtOptions
{
    Issuer = jwtIssuer,
    Audience = jwtAudience,
    SigningKey = signingKey
});
builder.Services.AddScoped<TenantAuthService>();
builder.Services.AddScoped<TenantAdminAccess>();
builder.Services.AddSingleton<TenantSuspension>();
builder.Services.AddScoped<PlatformAdminAuth>();
builder.Services.AddScoped<IAuthorizationHandler, PlatformAdminHandler>();
builder.Services.AddHttpClient<ProductImageStorage>();
builder.Services.AddScoped<ProductImageService>();
builder.Services.AddScoped<StoreEditor>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddSingleton<ProductImageCleaner>();
builder.Services.AddHostedService(services => services.GetRequiredService<ProductImageCleaner>());
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,
            ValidateAudience = true,
            ValidAudience = jwtAudience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(signingKeyBytes),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(TenantAuthService.AdminPolicy, policy => policy
        .RequireAuthenticatedUser()
        .RequireClaim("scope", TenantAuthService.AdminScope));
    options.AddPolicy(PlatformAdminAuth.Policy, policy => policy
        .RequireAuthenticatedUser()
        .AddRequirements(new PlatformAdminRequirement()));
});
builder.Services.AddCors(options =>
{
    options.AddPolicy("AngularDevelopment", policy =>
    {
        policy
            .WithOrigins("http://localhost:4200")
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(5),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("coupon", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

if (args.Contains(ProductImageImporter.Command))
{
    await ProductImageImporter.RunAsync(app.Services);
    return;
}

if (args.Contains(PlatformAdminCommand.Command))
{
    Environment.ExitCode = await PlatformAdminCommand.RunAsync(app.Services, args);
    return;
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.UseRouting();
app.UseCors("AngularDevelopment");
app.UseMiddleware<TenantSuspensionMiddleware>();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
