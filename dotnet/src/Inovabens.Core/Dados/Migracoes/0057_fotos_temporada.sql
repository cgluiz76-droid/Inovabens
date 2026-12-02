-- Fotos da temporada: o usuário escolhe quais fotos aparecem na página de temporada do site e a capa dela
-- (pode ser diferente da capa de venda). Sem nenhuma marcada, a temporada usa as fotos públicas.
ALTER TABLE "imovel_midias" ADD COLUMN IF NOT EXISTS "temporada" boolean NOT NULL DEFAULT false;
ALTER TABLE "imovel_midias" ADD COLUMN IF NOT EXISTS "capa_temporada" boolean NOT NULL DEFAULT false;
