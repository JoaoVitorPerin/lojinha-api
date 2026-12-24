-- O painel aberto conta os pedidos aguardando a cada 30 segundos; o índice evita ler o histórico.
create index "IX_Orders_TenantId_Pending" on public."Orders" ("TenantId")
    where "Status" = 'aguardando-whatsapp';
