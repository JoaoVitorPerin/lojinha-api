-- Logo e favicon enviados como arquivo, com o mesmo envio e a mesma limpeza das demais imagens.
-- O endereço em uso continua em tenants.logo_url e tenants.favicon_url.
alter table public."ProductImages"
    add column "StoreTenantId" uuid references public.tenants (id) on delete set null,
    drop constraint "CK_ProductImages_SingleUse",
    add constraint "CK_ProductImages_SingleUse"
        check (num_nonnulls("ProductId", "HomeTenantId", "StoreTenantId") <= 1),
    add constraint "CK_ProductImages_StoreDiscarded"
        check ("DiscardedAt" is null or "StoreTenantId" is null);

create index "IX_ProductImages_StoreTenantId"
    on public."ProductImages" ("StoreTenantId")
    where "StoreTenantId" is not null;
