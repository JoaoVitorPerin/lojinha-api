-- Categorias por loja. Cada produto pertence a no máximo uma.
create table public."Categories" (
    "Id" uuid primary key default gen_random_uuid(),
    "TenantId" uuid not null references public.tenants (id) on delete cascade,
    "Name" varchar(40) not null,
    "Slug" varchar(40) not null,
    -- Posição no menu da loja; nulo quando a categoria não é exibida.
    "MenuPosition" smallint,
    "CreatedAt" timestamptz not null default now(),
    constraint "CK_Categories_Slug" check ("Slug" ~ '^[a-z0-9]+(-[a-z0-9]+)*$'),
    constraint "CK_Categories_MenuPosition" check ("MenuPosition" between 1 and 5)
);

create unique index ux_categories_tenant_slug
    on public."Categories" ("TenantId", "Slug");

-- Com as posições de 1 a 5, garante no máximo cinco categorias no menu por loja.
create unique index ux_categories_tenant_menu_position
    on public."Categories" ("TenantId", "MenuPosition")
    where "MenuPosition" is not null;

alter table public."Categories" enable row level security;
revoke all on public."Categories" from anon, authenticated, service_role;

alter table public."Products"
    add column "CategoryId" uuid references public."Categories" ("Id") on delete set null;

create index "IX_Products_CategoryId"
    on public."Products" ("CategoryId");
