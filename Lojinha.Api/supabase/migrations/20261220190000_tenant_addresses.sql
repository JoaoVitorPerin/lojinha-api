-- User addresses are isolated by both tenant and Identity user.
create unique index if not exists ux_aspnetusers_id_tenant
    on public."AspNetUsers" ("Id", "TenantId");

create table public."TenantAddresses" (
    "Id" uuid primary key,
    "TenantId" uuid not null references public.tenants (id) on delete cascade,
    "UserId" uuid not null,
    "Label" varchar(50) not null,
    "PostalCode" varchar(9) not null,
    "Street" varchar(200) not null,
    "Number" varchar(30) not null,
    "Complement" varchar(100) not null default '',
    "Reference" varchar(150) not null default '',
    "Neighborhood" varchar(100) not null,
    "City" varchar(100) not null,
    "State" varchar(2) not null,
    "IsPreferred" boolean not null default false,
    "CreatedAt" timestamptz not null default now(),
    constraint "FK_TenantAddresses_AspNetUsers_UserId_TenantId"
        foreign key ("UserId", "TenantId")
        references public."AspNetUsers" ("Id", "TenantId")
        on delete cascade,
    constraint "CK_TenantAddresses_PostalCode"
        check ("PostalCode" ~ '^[0-9]{5}-?[0-9]{3}$'),
    constraint "CK_TenantAddresses_State"
        check ("State" ~ '^[A-Z]{2}$')
);

create index "IX_TenantAddresses_TenantId_UserId"
    on public."TenantAddresses" ("TenantId", "UserId");

create unique index ux_tenantaddresses_preferred
    on public."TenantAddresses" ("TenantId", "UserId")
    where "IsPreferred" = true;

alter table public."TenantAddresses" enable row level security;
revoke all on public."TenantAddresses" from anon, authenticated, service_role;
