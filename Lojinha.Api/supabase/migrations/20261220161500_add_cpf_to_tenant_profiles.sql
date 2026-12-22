alter table public.tenant_profiles
    add column cpf text,
    add constraint tenant_profiles_cpf_format_check
        check (cpf is null or cpf ~ '^[0-9]{11}$');

create or replace function public.create_tenant_profile_for_new_user()
returns trigger
language plpgsql
security definer
set search_path = ''
as $$
declare
    matched_tenant_id uuid;
    normalized_cpf text;
begin
    select id
      into matched_tenant_id
      from public.tenants
     where slug = new.raw_user_meta_data ->> 'tenant_slug';

    if matched_tenant_id is null then
        raise exception 'A valid tenant is required to create an account';
    end if;

    normalized_cpf := nullif(
        regexp_replace(coalesce(new.raw_user_meta_data ->> 'cpf', ''), '[^0-9]', '', 'g'),
        ''
    );

    insert into public.tenant_profiles (tenant_id, user_id, full_name, phone, cpf)
    values (
        matched_tenant_id,
        new.id,
        coalesce(nullif(new.raw_user_meta_data ->> 'full_name', ''), 'Cliente'),
        coalesce(nullif(new.raw_user_meta_data ->> 'phone', ''), ''),
        normalized_cpf
    )
    on conflict (tenant_id, user_id) do nothing;

    return new;
end;
$$;
