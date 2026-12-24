-- Página inicial personalizada por loja. Sem linha, a API usa a página padrão.
create table public."TenantHomes" (
    "TenantId" uuid primary key references public.tenants (id) on delete cascade,
    -- Benefícios, banners e carrosséis na ordem de exibição; o formato é validado pela API.
    "Content" jsonb not null,
    "UpdatedAt" timestamptz not null default now()
);

alter table public."TenantHomes" enable row level security;
revoke all on public."TenantHomes" from anon, authenticated, service_role;

-- As imagens dos banners usam o mesmo envio e a mesma limpeza das imagens de produtos.
-- Uma imagem está em uso quando pertence a um produto ou à página inicial de uma loja.
alter table public."ProductImages"
    add column "HomeTenantId" uuid
        references public."TenantHomes" ("TenantId") on delete set null,
    add constraint "CK_ProductImages_SingleUse"
        check ("ProductId" is null or "HomeTenantId" is null),
    add constraint "CK_ProductImages_HomeDiscarded"
        check ("DiscardedAt" is null or "HomeTenantId" is null);

create index "IX_ProductImages_HomeTenantId"
    on public."ProductImages" ("HomeTenantId")
    where "HomeTenantId" is not null;
