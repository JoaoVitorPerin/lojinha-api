alter table public."AspNetUsers"
    alter column "Cpf" type varchar(14),
    add column if not exists "ReceiveOffers" boolean not null default false,
    add column if not exists "ReferralCode" varchar(100);
