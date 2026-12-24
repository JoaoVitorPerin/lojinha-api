-- Pedidos dos clientes. Nome, preço e endereço são cópias do momento da compra, então mudar o
-- produto ou o cadastro depois não altera pedidos já feitos.
create table public."Orders" (
    "Id" uuid primary key,
    "TenantId" uuid not null references public.tenants (id) on delete cascade,
    "UserId" uuid not null,
    "Number" integer not null,
    "RequestKey" uuid not null,
    "Status" varchar(20) not null default 'aguardando-whatsapp',
    "CustomerName" varchar(100) not null,
    "CustomerPhone" varchar(30) not null,
    "Address" jsonb not null,
    "TotalCents" bigint not null,
    "CreatedAt" timestamptz not null default now(),
    "UpdatedAt" timestamptz not null default now(),
    constraint "FK_Orders_AspNetUsers_UserId_TenantId"
        foreign key ("UserId", "TenantId") references public."AspNetUsers" ("Id", "TenantId"),
    constraint "CK_Orders_Status"
        check ("Status" in ('aguardando-whatsapp', 'confirmado', 'entregue', 'cancelado')),
    constraint "CK_Orders_TotalCents" check ("TotalCents" > 0)
);

-- Numeração própria de cada loja; atende também a lista do painel, do mais novo ao mais antigo.
create unique index "UX_Orders_TenantId_Number" on public."Orders" ("TenantId", "Number");
create index "IX_Orders_UserId_Number" on public."Orders" ("UserId", "Number");
-- A mesma tentativa enviada duas vezes gera um só pedido.
create unique index "UX_Orders_UserId_RequestKey" on public."Orders" ("UserId", "RequestKey");

create table public."OrderItems" (
    "OrderId" uuid not null references public."Orders" ("Id") on delete cascade,
    "Position" smallint not null,
    "ProductId" uuid references public."Products" ("Id") on delete set null,
    "ProductName" varchar(120) not null,
    "SizeName" varchar(20),
    "UnitPriceCents" integer not null,
    "Quantity" integer not null,
    primary key ("OrderId", "Position"),
    constraint "CK_OrderItems_UnitPriceCents" check ("UnitPriceCents" > 0),
    constraint "CK_OrderItems_Quantity" check ("Quantity" between 1 and 99)
);

create index "IX_OrderItems_ProductId" on public."OrderItems" ("ProductId");

create table public."OrderCounters" (
    "TenantId" uuid primary key references public.tenants (id) on delete cascade,
    "LastNumber" integer not null
);

alter table public."Orders" enable row level security;
alter table public."OrderItems" enable row level security;
alter table public."OrderCounters" enable row level security;
revoke all on public."Orders", public."OrderItems", public."OrderCounters"
    from anon, authenticated, service_role;
