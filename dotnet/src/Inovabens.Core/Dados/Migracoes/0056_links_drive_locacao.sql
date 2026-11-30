-- Locação: laudo de vistoria e contrato assinado por link do Google Drive.
-- Arquivos acima de 25 MB não passam pelo envio do sistema: o usuário sobe no Drive e cola o link.
ALTER TABLE "vistorias" ADD COLUMN IF NOT EXISTS "laudo_link" varchar(500);
ALTER TABLE "contratos_locacao" ADD COLUMN IF NOT EXISTS "contrato_link" varchar(500);
