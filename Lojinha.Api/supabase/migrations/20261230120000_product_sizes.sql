-- Tamanhos dos produtos de vestuário, com a quantidade disponível de cada um.
-- O nome é livre ("M", "42", "0-3 meses"): cada tipo de peça usa a numeração que quiser.
alter table public."Products"
    add column "IsClothing" boolean not null default false;

-- A chave primária já atende a busca dos tamanhos de um ou vários produtos.
create table public."ProductSizes" (
    "ProductId" uuid not null references public."Products" ("Id") on delete cascade,
    "Name" varchar(20) not null,
    "Position" smallint not null,
    "Stock" integer not null,
    primary key ("ProductId", "Name"),
    constraint "CK_ProductSizes_Stock" check ("Stock" between 0 and 9999)
);

alter table public."ProductSizes" enable row level security;
revoke all on public."ProductSizes" from anon, authenticated, service_role;
