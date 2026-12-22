create table public.tenants (
    id uuid primary key default gen_random_uuid(),
    slug text not null unique
        check (slug ~ '^[a-z0-9-]{1,40}$'),
    name text not null,
    created_at timestamptz not null default now()
);

insert into public.tenants (slug, name)
values
    ('padaria-do-ze', 'Padaria do Zé'),
    ('moda-bella', 'Moda Bella')
on conflict (slug) do update set name = excluded.name;

create table public.tenant_profiles (
    id uuid primary key default gen_random_uuid(),
    tenant_id uuid not null references public.tenants (id) on delete cascade,
    user_id uuid not null references auth.users (id) on delete cascade,
    full_name text not null,
    phone text not null,
    created_at timestamptz not null default now(),
    unique (tenant_id, user_id)
);

alter table public.tenants enable row level security;
alter table public.tenant_profiles enable row level security;

create policy "Tenants are publicly readable"
    on public.tenants for select
    using (true);

create policy "Users can read their own tenant profiles"
    on public.tenant_profiles for select
    using (user_id = (select auth.uid()));

create policy "Users can create their own tenant profiles"
    on public.tenant_profiles for insert
    with check (user_id = (select auth.uid()));

grant select on public.tenants to anon, authenticated;
grant select, insert on public.tenant_profiles to authenticated;

create or replace function public.create_tenant_profile_for_new_user()
returns trigger
language plpgsql
security definer
set search_path = ''
as $$
declare
    matched_tenant_id uuid;
begin
    select id
      into matched_tenant_id
      from public.tenants
     where slug = new.raw_user_meta_data ->> 'tenant_slug';

    if matched_tenant_id is null then
        raise exception 'A valid tenant is required to create an account';
    end if;

    insert into public.tenant_profiles (tenant_id, user_id, full_name, phone)
    values (
        matched_tenant_id,
        new.id,
        coalesce(nullif(new.raw_user_meta_data ->> 'full_name', ''), 'Cliente'),
        coalesce(nullif(new.raw_user_meta_data ->> 'phone', ''), '')
    )
    on conflict (tenant_id, user_id) do nothing;

    return new;
end;
$$;

create trigger on_auth_user_created_create_tenant_profile
    after insert on auth.users
    for each row execute function public.create_tenant_profile_for_new_user();
