-- Busca de produtos por pedaço do nome ou da descrição, sem diferenciar acentos e maiúsculas.
create extension if not exists pg_trgm with schema extensions;
create extension if not exists btree_gin with schema extensions;

-- Tira acentos, passa para minúsculas e troca o que não é letra ou número por um espaço.
-- ProductSearchController.Normalize aplica a mesma regra ao termo digitado; mude os dois juntos.
create function public.normalize_search(value text)
returns text
language sql
immutable
strict
parallel safe
set search_path = ''
as $$
    select btrim(regexp_replace(
        lower(regexp_replace(normalize(value, NFKD), '[\u0300-\u036f]+', '', 'g')),
        '[^a-z0-9]+', ' ', 'g'));
$$;

revoke all on function public.normalize_search(text) from public, anon, authenticated;

-- Mantidas pelo próprio banco sempre que o nome ou a descrição mudam.
alter table public."Products"
    add column "SearchName" text not null
        generated always as (public.normalize_search("Name"::text)) stored,
    add column "SearchText" text not null
        generated always as (
            public.normalize_search("Name"::text || ' ' || coalesce("Description"::text, ''))
        ) stored;

-- A loja faz parte do índice: a busca não percorre produtos das outras.
create index "IX_Products_Search"
    on public."Products" using gin ("TenantId", "SearchText" gin_trgm_ops)
    where "IsActive";
