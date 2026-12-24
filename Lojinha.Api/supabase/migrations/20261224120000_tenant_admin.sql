-- Administração da loja: dados editáveis do tenant e acesso de administrador.
alter table public.tenants
    add column if not exists whatsapp varchar(13) not null default '',
    add column if not exists logo_url varchar(500),
    add column if not exists favicon_url varchar(500),
    add column if not exists primary_color varchar(7) not null default '#0a58ca'
        check (primary_color ~ '^#[0-9a-fA-F]{6}$'),
    add column if not exists background_color varchar(7) not null default '#ffffff'
        check (background_color ~ '^#[0-9a-fA-F]{6}$'),
    add column if not exists text_color varchar(7) not null default '#222222'
        check (text_color ~ '^#[0-9a-fA-F]{6}$');

-- Mantém a identidade que as lojas já exibem no frontend.
update public.tenants
   set whatsapp = '5541992798645',
       logo_url = '/logos/padaria-do-ze.svg',
       favicon_url = '/favicons/padaria-do-ze.svg',
       primary_color = '#d62828',
       background_color = '#fff8f0',
       text_color = '#2b2b2b'
 where slug = 'padaria-do-ze' and whatsapp = '';

update public.tenants
   set whatsapp = '5541999990002',
       logo_url = '/logos/moda-bella.svg',
       favicon_url = '/favicons/moda-bella.svg',
       primary_color = '#6a4c93',
       background_color = '#ffffff',
       text_color = '#1f1f1f'
 where slug = 'moda-bella' and whatsapp = '';

-- Nenhum endpoint concede este papel; a liberação é feita diretamente no banco.
alter table public."AspNetUsers"
    add column if not exists "IsAdmin" boolean not null default false;

-- Separa as sessões do painel das sessões de cliente.
alter table public."RefreshTokens"
    add column if not exists "IsAdmin" boolean not null default false;
