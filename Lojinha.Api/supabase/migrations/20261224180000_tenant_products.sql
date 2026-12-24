-- Catálogo de produtos, isolado por loja. Preços em centavos inteiros.
create table public."Products" (
    "Id" uuid primary key default gen_random_uuid(),
    "TenantId" uuid not null references public.tenants (id) on delete cascade,
    "Name" varchar(120) not null,
    "Description" varchar(2000),
    "PriceCents" integer not null,
    "DiscountPriceCents" integer,
    "ImageUrl" varchar(500),
    "IsActive" boolean not null default true,
    "CreatedAt" timestamptz not null default now(),
    constraint "CK_Products_PriceCents" check ("PriceCents" > 0),
    constraint "CK_Products_DiscountPriceCents"
        check ("DiscountPriceCents" > 0 and "DiscountPriceCents" < "PriceCents")
);

create index "IX_Products_TenantId_CreatedAt"
    on public."Products" ("TenantId", "CreatedAt" desc);

alter table public."Products" enable row level security;
revoke all on public."Products" from anon, authenticated, service_role;

-- Produtos de exemplo que o frontend já exibia; podem ser editados ou desativados no painel.
insert into public."Products"
    ("TenantId", "Name", "PriceCents", "DiscountPriceCents", "ImageUrl", "CreatedAt")
select tenant.id, item.name, item.price, item.discount, item.image,
       now() - item.position * interval '1 minute'
  from (values
    ('padaria-do-ze', 1, 'Pão francês (kg)', 2490, 1890, 'https://images.unsplash.com/photo-1509440159596-0249088772ff?auto=format&fit=crop&w=640&q=80'),
    ('padaria-do-ze', 2, 'Bolo de cenoura', 3500, null::integer, 'https://images.unsplash.com/photo-1578985545062-69928b1d9587?auto=format&fit=crop&w=640&q=80'),
    ('padaria-do-ze', 3, 'Café coado 500ml', 1500, 1200, 'https://images.unsplash.com/photo-1442512595331-e89e73853f31?auto=format&fit=crop&w=640&q=80'),
    ('padaria-do-ze', 4, 'Pão de forma', 1890, null::integer, 'https://images.unsplash.com/photo-1586444248902-2f64eddc13df?auto=format&fit=crop&w=640&q=80'),
    ('padaria-do-ze', 5, 'Torrada', 4000, 3500, 'https://images.unsplash.com/photo-1484723091739-30a097e8f929?auto=format&fit=crop&w=640&q=80'),
    ('padaria-do-ze', 6, 'Coca Cola 2L', 1600, 1200, 'https://images.unsplash.com/photo-1554866585-cd94860890b7?auto=format&fit=crop&w=640&q=80'),
    ('padaria-do-ze', 7, 'Suco de laranja', 1890, null::integer, 'https://images.unsplash.com/photo-1600271886742-f049cd451bba?auto=format&fit=crop&w=640&q=80'),
    ('padaria-do-ze', 8, 'Água mineral', 3500, null::integer, 'https://images.unsplash.com/photo-1564419320461-6870880221ad?auto=format&fit=crop&w=640&q=80'),
    ('padaria-do-ze', 9, 'Refrigerante 2L', 1200, null::integer, 'https://images.unsplash.com/photo-1629203851122-3726ecdf080e?auto=format&fit=crop&w=640&q=80'),
    ('moda-bella', 1, 'Vestido midi', 25000, 18990, 'https://images.unsplash.com/photo-1595777457583-95e059d581b8?auto=format&fit=crop&w=640&q=80'),
    ('moda-bella', 2, 'Blusa de linho', 13000, 9990, 'https://images.unsplash.com/photo-1483985988355-763728e1935b?auto=format&fit=crop&w=640&q=80'),
    ('moda-bella', 3, 'Calça pantalona', 17990, 14990, 'https://images.unsplash.com/photo-1594633312681-425c7b97ccd1?auto=format&fit=crop&w=640&q=80'),
    ('moda-bella', 4, 'Bolsa transversal', 15990, 13990, 'https://images.unsplash.com/photo-1584917865442-de89df76afd3?auto=format&fit=crop&w=640&q=80'),
    ('moda-bella', 5, 'Sandália de tiras', 11990, null::integer, 'https://images.unsplash.com/photo-1543163521-1bf539c55dd2?auto=format&fit=crop&w=640&q=80'),
    ('moda-bella', 6, 'Jaqueta jeans', 21990, 18990, 'https://images.unsplash.com/photo-1551028719-00167b16eac5?auto=format&fit=crop&w=640&q=80'),
    ('moda-bella', 7, 'Camisa oversized', 13990, null::integer, 'https://images.unsplash.com/photo-1551488831-00ddcb6c6bd3?auto=format&fit=crop&w=640&q=80'),
    ('moda-bella', 8, 'Vestido casual', 18990, 15990, 'https://images.unsplash.com/photo-1529139574466-a303027c1d8b?auto=format&fit=crop&w=640&q=80'),
    ('moda-bella', 9, 'Blazer feminino', 25990, 22990, 'https://images.unsplash.com/photo-1591047139829-d91aecb6caea?auto=format&fit=crop&w=640&q=80'),
    ('moda-bella', 10, 'Saia midi', 12990, null::integer, 'https://images.unsplash.com/photo-1583496661160-fb5886a0aaaa?auto=format&fit=crop&w=640&q=80')
  ) as item (slug, position, name, price, discount, image)
  join public.tenants tenant on tenant.slug = item.slug;
