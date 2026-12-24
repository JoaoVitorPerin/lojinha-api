-- Administração da plataforma: contas master e suspensão de lojas.

-- Nulo enquanto a loja está ativa. Suspender não apaga nem altera nenhum dado da loja.
alter table public.tenants
    add column suspended_at timestamptz;

-- Endereços usados pelo próprio site não podem virar loja.
alter table public.tenants
    add constraint "CK_tenants_reserved_slug"
        check (slug not in ('master', 'loja-indisponivel', 'nao-encontrada'));

-- Contas que administram a plataforma. Ficam fora de "AspNetUsers" porque não pertencem a
-- nenhuma loja. Nenhum endpoint cria contas aqui: use "dotnet run -- criar-master <e-mail>".
create table public."PlatformAdmins" (
    "Id" uuid primary key,
    -- Sempre em minúsculas.
    "Email" varchar(254) not null unique check ("Email" = lower("Email")),
    "PasswordHash" text not null,
    -- Vai no token; trocar o valor encerra todas as sessões da conta.
    "SecurityStamp" uuid not null,
    "AccessFailedCount" integer not null default 0,
    "LockoutEnd" timestamptz,
    "CreatedAt" timestamptz not null default now()
);

alter table public."PlatformAdmins" enable row level security;
revoke all on public."PlatformAdmins" from anon, authenticated, service_role;
