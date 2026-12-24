-- Estoque dos produtos que não são vestuário. Nulo vende sem controlar a quantidade;
-- no vestuário fica sempre nulo, pois a quantidade é de cada tamanho.
alter table public."Products"
    add column "Stock" integer,
    add constraint "CK_Products_Stock" check ("Stock" between 0 and 9999),
    add constraint "CK_Products_StockClothing" check (not "IsClothing" or "Stock" is null);

-- Diz se o item baixou estoque, para o cancelamento devolver só o que foi retirado.
alter table public."OrderItems"
    add column "TookStock" boolean not null default false;

update public."OrderItems" set "TookStock" = true where "SizeName" is not null;
