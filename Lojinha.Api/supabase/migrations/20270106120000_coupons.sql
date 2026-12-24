-- Cupons de cada loja: porcentagem, valor fixo ou só um benefício descrito, como um brinde.
create table public."Coupons" (
    "Id" uuid primary key,
    "TenantId" uuid not null references public.tenants (id) on delete cascade,
    "Code" varchar(30) not null,
    "PercentOff" smallint,
    "CentsOff" integer,
    "Description" varchar(150),
    "MinimumCents" integer,
    "MaxUses" integer,
    "Uses" integer not null default 0,
    -- Último dia em que vale, no horário de Brasília.
    "ValidUntil" date,
    "IsActive" boolean not null default true,
    "CreatedAt" timestamptz not null default now(),
    constraint "CK_Coupons_Code" check ("Code" ~ '^[A-Z0-9][A-Z0-9_-]{2,29}$'),
    constraint "CK_Coupons_PercentOff" check ("PercentOff" between 1 and 100),
    constraint "CK_Coupons_CentsOff" check ("CentsOff" > 0),
    constraint "CK_Coupons_Benefit" check (
        num_nonnulls("PercentOff", "CentsOff") = 1
        or (num_nonnulls("PercentOff", "CentsOff") = 0 and "Description" is not null)),
    constraint "CK_Coupons_MinimumCents" check ("MinimumCents" > 0),
    constraint "CK_Coupons_MaxUses" check ("MaxUses" > 0),
    constraint "CK_Coupons_Uses" check ("Uses" >= 0)
);

create unique index "UX_Coupons_TenantId_Code" on public."Coupons" ("TenantId", "Code");

-- "TotalCents" continua sendo a soma dos produtos; o cliente paga esse valor menos o desconto.
-- Código e descrição são cópias: mudar o cupom depois não altera pedidos já feitos.
alter table public."Orders"
    add column "CouponId" uuid references public."Coupons" ("Id") on delete set null,
    add column "CouponCode" varchar(30),
    add column "CouponDescription" varchar(150),
    add column "DiscountCents" bigint not null default 0,
    add constraint "CK_Orders_DiscountCents" check ("DiscountCents" between 0 and "TotalCents");

create index "IX_Orders_CouponId" on public."Orders" ("CouponId") where "CouponId" is not null;

alter table public."Coupons" enable row level security;
revoke all on public."Coupons" from anon, authenticated, service_role;
