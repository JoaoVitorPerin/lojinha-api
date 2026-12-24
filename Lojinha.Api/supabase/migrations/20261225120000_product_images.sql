-- Imagens dos produtos, guardadas no Supabase Storage.
-- Leitura pública pelo endereço do arquivo. Sem políticas em storage.objects, só a API,
-- que usa a chave secreta, consegue enviar ou apagar.
insert into storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
values ('product-images', 'product-images', true, 5242880, array['image/webp'])
on conflict (id) do update set
    public = excluded.public,
    file_size_limit = excluded.file_size_limit,
    allowed_mime_types = excluded.allowed_mime_types;

-- Todo arquivo do bucket tem uma linha aqui, criada antes do envio. A linha só some depois
-- que o arquivo é apagado; por isso nenhum arquivo fica esquecido no Storage.
create table public."ProductImages" (
    "Id" uuid primary key,
    -- Sem chave estrangeira: se a loja for excluída, a linha precisa sobreviver até a limpeza.
    "TenantId" uuid not null,
    -- Nulo enquanto o produto não foi salvo ou quando a imagem deixou de ser usada.
    "ProductId" uuid references public."Products" ("Id") on delete set null,
    "Position" smallint not null default 0,
    "CreatedAt" timestamptz not null default now(),
    -- Preenchido quando a imagem foi descartada e espera a exclusão do arquivo.
    "DiscardedAt" timestamptz,
    constraint "CK_ProductImages_Discarded" check ("DiscardedAt" is null or "ProductId" is null)
);

create index "IX_ProductImages_ProductId"
    on public."ProductImages" ("ProductId", "Position");

create index "IX_ProductImages_Unused"
    on public."ProductImages" ("CreatedAt")
    where "ProductId" is null;

alter table public."ProductImages" enable row level security;
revoke all on public."ProductImages" from anon, authenticated, service_role;
