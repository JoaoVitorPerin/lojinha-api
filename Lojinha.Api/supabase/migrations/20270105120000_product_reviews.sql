-- Avaliações de quem comprou e recebeu o produto; a API confere a compra antes de gravar.
create table public."ProductReviews" (
    -- UUID v7, que cresce com o tempo: ordenar por ele traz as mais recentes primeiro.
    "Id" uuid primary key,
    "TenantId" uuid not null references public.tenants (id) on delete cascade,
    "ProductId" uuid not null references public."Products" ("Id") on delete cascade,
    "UserId" uuid not null,
    "Rating" smallint not null,
    "Title" varchar(100) not null,
    "Comment" varchar(1000),
    -- Primeiro nome na época; nulo quando o cliente preferiu não se identificar.
    "AuthorName" varchar(50),
    "IsHidden" boolean not null default false,
    "CreatedAt" timestamptz not null default now(),
    constraint "FK_ProductReviews_AspNetUsers_UserId_TenantId"
        foreign key ("UserId", "TenantId") references public."AspNetUsers" ("Id", "TenantId") on delete cascade,
    constraint "CK_ProductReviews_Rating" check ("Rating" between 1 and 5)
);

create unique index "UX_ProductReviews_UserId_ProductId" on public."ProductReviews" ("UserId", "ProductId");
-- Página do produto: a lista e a média saem só do índice das visíveis.
create index "IX_ProductReviews_ProductId_Visible" on public."ProductReviews" ("ProductId", "Id")
    include ("Rating") where not "IsHidden";
create index "IX_ProductReviews_TenantId_Id" on public."ProductReviews" ("TenantId", "Id");

alter table public."ProductReviews" enable row level security;
revoke all on public."ProductReviews" from anon, authenticated, service_role;
