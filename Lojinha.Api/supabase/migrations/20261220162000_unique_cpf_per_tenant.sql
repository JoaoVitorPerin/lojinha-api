create unique index tenant_profiles_tenant_cpf_unique
    on public.tenant_profiles (tenant_id, cpf)
    where cpf is not null;
