# NovelShelf

Leia web novels, **mangás, manhwas, manhuas e HQs** no seu **Kindle**, sem jailbreak, sem servidor na nuvem e sem Calibre.

O NovelShelf é um app desktop (Linux e Windows) que busca obras na web, baixa os capítulos para uma biblioteca no seu PC, monta **um livro por obra** e envia o livro para o Kindle pelo cabo USB. Quando saem capítulos novos, você baixa e reenvia: o livro no Kindle é **substituído**, sem criar cópias, e a leitura continua de onde parou.

> - **Novels:** [Novel Mania](https://novelmania.com.br) e [Illusia](https://illusia.com.br).
> - **Mangás, manhwas, manhuas e HQs:** mais de 160 sites em português pelas extensões do Mihon mantidas pelo [Project Nox](https://github.com/ProjectNox-org/manga-extensoes). As páginas são cortadas e ajustadas à tela do Kindle.

---

## Sumário

- [Por que existe](#por-que-existe)
- [Como funciona](#como-funciona)
- [Instalação](#instalação)
- [Uso](#uso)
- [Mangás, manhwas e HQs](#mangás-manhwas-e-hqs)
- [Kindle: detalhes importantes](#kindle-detalhes-importantes)
- [Arquitetura](#arquitetura)
- [Rodar a partir do código](#rodar-a-partir-do-código)
- [Uso responsável](#uso-responsável)
- [Limitações conhecidas](#limitações-conhecidas)
- [Roadmap](#roadmap)
- [Contribuir](#contribuir)
- [Licença e créditos](#licença-e-créditos)

---

## Por que existe

Ler novel no navegador do Kindle é lento e cansativo. O caminho comum é baixar capítulo por capítulo, converter no Calibre e copiar para o Kindle. Isso vira trabalho manual a cada capítulo novo, e ainda deixa livros duplicados no aparelho.

O NovelShelf automatiza esse fluxo inteiro:

1. **Buscar** a novel pelo nome ou colar o link.
2. **Escolher quantos capítulos** baixar.
3. **Enviar para o Kindle** com um clique.

## Como funciona

```
 Novel Mania ──HTML──▶ Fonte (parser) ──▶ Biblioteca local (SQLite)
                                              │
                                              ▼
                                    Gerador de livro
                                   ├── EPUB  (guardado no PC)
                                   └── AZW3  (formato do Kindle)
                                              │
                                     cabo USB │ (disco ou MTP)
                                              ▼
                              Kindle: documents/NovelShelf/<novel>.azw3
```

- **Biblioteca incremental.** Cada capítulo baixado fica salvo no PC. O próximo download continua do último capítulo salvo, seguindo o link "próximo capítulo" do site. Isso também pega capítulos lançados depois.
- **Um livro por novel.** O livro é sempre gerado de novo com **todos** os capítulos salvos, mantendo o mesmo identificador (UUID/ASIN) e o mesmo nome de arquivo.
- **AZW3 nativo.** O Kindle não abre EPUB enviado pelo cabo, só pelo e-mail da Amazon. Por isso o app gera AZW3 (KF8) com um escritor próprio em C#, sem depender do Calibre.
- **Envio igual ao do Calibre.** O app detecta o Kindle conectado, copia o livro para `documents/NovelShelf/` e substitui a versão anterior. A capa vai para `system/thumbnails` para aparecer na biblioteca do Kindle.

## Instalação

Baixe a última versão em **[Releases](../../releases)**:

| Sistema | Arquivo | Como abrir |
|---|---|---|
| Linux x64 (AppImage) | `NovelShelf-vX.Y.Z-x86_64.AppImage` | `chmod +x` e dê dois cliques (ou `./NovelShelf-vX.Y.Z-x86_64.AppImage`) |
| Linux x64 | `NovelShelf-vX.Y.Z-linux-x64.tar.gz` | extraia e rode `./NovelShelf` |
| Windows x64 | `NovelShelf-vX.Y.Z-win-x64.zip` | extraia e rode `NovelShelf.exe` |

Os executáveis já trazem o runtime do .NET. Não é preciso instalar nada.

## Uso

1. **Buscar novels.** Digite o nome ou cole o link da novel (ou de um capítulo) e clique na novel para ver sinopse, gêneros e total de capítulos.
2. **Adicionar à biblioteca.** A novel vai para a aba **Biblioteca**.
3. **Baixar capítulos.** Escolha quantos capítulos baixar (padrão: 50) e clique em **Baixar**. Dá para cancelar; o que já baixou fica salvo.
4. **Enviar para o Kindle.** Conecte o Kindle no USB, desbloqueie a tela e clique em **Enviar**. O app gera o livro e copia para o aparelho.
5. **Ejetar.** Clique em **Ejetar**, na biblioteca ou na página Kindle, e desconecte o cabo. Só depois de ejetar o Kindle atualiza a biblioteca.
   - **Linux:** usa o `gio`, como o gerenciador de arquivos (disco USB e MTP).
   - **Windows:** usa o "Ejetar" do Explorer quando o Kindle aparece como disco. Em MTP não há o que ejetar: o app só avisa que o cabo pode sair.

Na **Biblioteca**, os botões no canto superior direito trocam entre **lista** e **grade de capas**; o app lembra a escolha. Clique com o botão direito numa obra para baixar, enviar, gerar o livro ou remover sem abrir os detalhes.

Acima da lista ficam a busca por título ou autor e os filtros: tipo (novel ou quadrinho), site de origem, situação no Kindle (novos para enviar, em dia, nunca enviados) e a ordenação (atualizados, título, adicionados).

**Downloads.** O botão **Baixar** põe a obra na fila e você pode continuar usando o app. Acompanhe tudo na página **Downloads**: progresso de cada obra, pausar, retomar, tirar da fila e mudar a ordem. Obras do mesmo site baixam uma de cada vez, para não sobrecarregar o site; sites diferentes baixam ao mesmo tempo. Se você fechar o app no meio, a fila volta sozinha na próxima vez.

**Atualização automática.** Ao abrir o app (e, se quiser, a cada 1 a 24 horas), o NovelShelf procura capítulos novos das obras que você já baixou até o último capítulo e põe na fila. Uma obra só conta como "baixada até o fim" depois que um download chega ao último capítulo publicado; para obras adicionadas antes desta versão, clique em **Baixar** uma vez. Quando chegam capítulos novos, aparece um aviso no app e uma notificação do sistema no Linux. Também dá para buscar na hora: botão **Buscar capítulos novos** na Biblioteca. **Plugar e sincronizar.** Ao plugar o cabo (ou ao abrir o app com o Kindle já plugado), o app busca capítulos novos, converte e envia todas as obras com novidades, sem nenhum clique. A página **Kindle** mostra em que passo está ("Convertendo e enviando 2 de 5…"), e no fim chega a notificação "X obras enviadas, pode ejetar". O app nunca ejeta sozinho: o botão de ejetar continua manual. Mangás e HQs também entram na atualização; as páginas já convertidas ficam em cache, então o envio só processa o que é novo. As duas opções vêm ligadas e podem ser desligadas na página **Kindle** (**Enviar ao conectar o Kindle** e **Incluir mangás e HQs**).

**Título, autor e capa.** Clique com o botão direito na obra e escolha **Editar detalhes…** (ou use o botão nos detalhes dela). Vale para novels, quadrinhos e arquivos do PC. O que veio da fonte continua guardado: campo vazio volta ao original, **Capa original** tira a capa escolhida, e baixar capítulos ou trocar o arquivo não apaga a edição. A capa pode ser JPG, PNG ou WebP e é reduzida ao tamanho da tela do Kindle. O livro continua sendo o mesmo para o Kindle: uma obra já enviada fica marcada como "Reenviar ao Kindle", e o próximo envio substitui o arquivo sem perder a posição de leitura.

**Volumes.** Obra muito longa fica pesada e lenta no Kindle. Nos detalhes da obra, em **Dividir em volumes**, escolha quantos capítulos vão em cada volume (0 = um livro só). Cada volume vira um arquivo próprio, como `Título — Vol. 03 (cap. 201–300)`. A capa de cada volume ganha uma faixa com "VOL. 03" na parte de baixo, para diferenciar os volumes também na grade de capas do Kindle. Quando saem capítulos novos, só o último volume é gerado e enviado de novo; os anteriores ficam como estão no Kindle. Se você mudar a divisão de uma obra já enviada, no próximo envio o app apaga do Kindle os arquivos antigos dela (só os da pasta `NovelShelf`) e manda os volumes novos. Vale para novels e quadrinhos.

**Estilo do livro.** Na página **Kindle**, em *Estilo dos livros*, você ajusta o recuo da primeira linha, o espaço entre parágrafos, o alinhamento (justificado ou à esquerda) e o título dos capítulos (como no site, só "Capítulo N" ou sem título). A prévia mostra o resultado na hora. Cada novel pode ter um estilo próprio: botão **Estilo do livro** nos detalhes dela. Ao mudar o estilo de uma obra já enviada, ela aparece como "Reenviar ao Kindle"; basta enviar de novo.

**Limpeza de texto.** Alguns sites colam avisos no meio do capítulo. Na mesma tela do estilo da novel (ou do livro importado), em *Limpeza de texto*, escreva uma regra por linha: todo parágrafo que tiver aquele texto sai do livro, sem diferença entre maiúsculas e minúsculas. Entre barras, a regra é uma expressão regular (`/^Leia em .*$/`). **Contar parágrafos removidos** mostra quantos cada regra tira antes de você salvar. A limpeza só acontece ao gerar o livro: o texto baixado fica inteiro na biblioteca, e apagar a regra traz tudo de volta. Um capítulo que ficaria vazio sai sem limpeza. Mudar as regras de uma obra já enviada marca ela como "Reenviar ao Kindle". O app já tira sozinho os avisos de doação e de venda de capítulos do Illusia; livros do Illusia enviados antes disso só ficam limpos quando forem gerados de novo.

**Reenviar.** Para mandar de novo algo que o app já considera enviado (um livro apagado no Kindle, um arquivo que chegou com defeito), clique com o botão direito na obra e escolha **Reenviar ao Kindle…**. Dá para marcar a obra inteira, um pacote de capítulos (do capítulo X ao Y; vão de novo os volumes que têm esses capítulos, ou o livro todo se a obra não for dividida) ou volumes específicos. Só marca: o reenvio acontece no próximo **Enviar** ou ao conectar o Kindle, se o envio automático estiver ligado. Nada é apagado do Kindle; o arquivo é substituído no lugar e a posição de leitura fica. Tamanho e tipo da letra continuam no menu *Aa* do próprio Kindle.

A lista mostra, para cada novel, quantos capítulos estão no PC e quantos já estão no Kindle. Por exemplo: *"Kindle tem 120 capítulos — 15 novos para enviar"*.

O botão **Gerar livro** cria o EPUB e o AZW3 sem enviar, para usar em outros leitores. **Abrir pasta** mostra onde os arquivos ficam.

### Livros do seu PC

**Importar arquivo**, na Biblioteca, aceita livros em TXT, EPUB, DOCX ou PDF e quadrinhos em CBZ, CBR ou PDF, vários de uma vez.

Um **TXT**, **EPUB** ou **DOCX** passa a funcionar como uma novel: gera EPUB e AZW3, vai para o Kindle, divide em volumes e aceita estilo próprio.

- **Capítulos do TXT:** uma linha como "Capítulo 3", "Chapter 3 - Título", "Parte II" ou "Prólogo" começa um capítulo. Sem essas linhas, um texto longo é dividido em partes.
- **Codificação do TXT:** UTF-8, UTF-16 com BOM ou Windows-1252.
- **EPUB:** capítulos vêm do sumário do livro; título, autor, sinopse, idioma e capa também são lidos. O texto usa o **Estilo do livro**: fontes e CSS do EPUB e links internos ficam de fora. As imagens do texto entram, reduzidas ao tamanho da tela do Kindle; SVG e imagem ilegível ficam de fora (o app avisa quantas). Tabelas viram uma linha de texto por linha. EPUB com DRM não é aceito.
- **DOCX:** os títulos do Word (Título 1, Título 2...) viram capítulos; sem eles valem as regras do TXT. Título e autor vêm das propriedades do documento. Imagens e tabelas seguem as regras do EPUB, e cada nota de rodapé vai para o fim do capítulo que a cita. Ficam de fora o sumário do Word, cabeçalho, rodapé, comentários, gráficos, SmartArt e a numeração automática dos títulos; equações viram texto corrido. O formato antigo (.doc) e arquivos com senha não são aceitos: salve como DOCX sem senha.
- **O arquivo original não é alterado.** O app guarda uma cópia do TXT, do EPUB ou do DOCX em `locais/`. Importar o mesmo arquivo de novo abre a obra que já existe.
- **Trocar arquivo:** saiu uma versão corrigida do livro? Clique com o botão direito na obra e escolha **Trocar arquivo…**. O texto novo entra na mesma obra, e o próximo envio substitui o livro no Kindle. Título, autor, capa, estilo e divisão em volumes não mudam; autor, sinopse e capa só são preenchidos se faltavam. O arquivo novo pode ser de outro formato (TXT, EPUB, DOCX ou PDF com texto). Quadrinhos não têm essa opção, porque uma obra pode juntar vários arquivos.

Um **CBZ** ou **CBR** segue o caminho dos quadrinhos: corte, quadro a quadro e volumes.

- **Uma série, uma obra.** Os arquivos da mesma série entram na mesma obra, em ordem (Vol 2 antes de Vol 10). O nome vem do `ComicInfo.xml` ou do nome do arquivo, e dá para corrigir antes de importar.
- **Capítulos:** cada arquivo é um capítulo. Se ele tiver várias pastas com imagens, cada pasta é um capítulo.
- **Volume novo depois:** importe com o mesmo nome de série. Se ele entrar antes do que já foi enviado, os volumes afetados são marcados para reenvio.
- **Páginas:** são copiadas sem alteração para `comics/`. O arquivo em si não é guardado.
- **CBR:** aceita RAR4 e RAR5, sólidos ou não. Com senha ou dividido em partes, o app avisa e não importa.

Um **PDF** pode entrar de dois jeitos. O app sugere um pelo conteúdo e você confirma antes de importar:

- **Como texto:** vira um livro, um por arquivo, que segue as regras do TXT. Linhas, hifens de fim de linha e parágrafos cortados entre páginas são juntados; cabeçalho, rodapé e número de página que se repetem saem. Os capítulos vêm dos marcadores do PDF ou de linhas como "Capítulo 3". As imagens ficam de fora (o app avisa quantas), e tabelas e colunas podem sair fora de ordem.
- **Como páginas:** cada página vira uma imagem (até 3000 px no lado maior) e segue as mesmas regras de série do CBZ e do CBR. É o caminho para HQ e livro escaneado. Um PDF com mais de 50 páginas é dividido em capítulos de 50.
- **Trocar o jeito:** um PDF já importado abre a obra que existe. Para importar do outro jeito, remova a obra antes.
- **Limites:** até 5000 páginas, sem senha. O PDF só é guardado em `locais/` quando entra como texto.
- **Livro grande demais:** se o app avisar que há páginas demais para um arquivo só, use **Dividir em volumes**.

### Onde ficam os dados

| Sistema | Pasta |
|---|---|
| Linux | `~/.local/share/NovelShelf/` |
| Windows | `%LOCALAPPDATA%\NovelShelf\` |

Dentro dela:

| Item | O que guarda |
|---|---|
| `library.db` | a biblioteca |
| `books/` | EPUB e AZW3 gerados |
| `covers/` | capas, inclusive as que você escolheu |
| `comics/` | páginas originais dos quadrinhos baixados ou importados e, em `comics/<obra>/cache/`, as páginas já convertidas |
| `locais/` | cópia dos TXT, EPUB, DOCX e PDF de texto que você importou e as imagens do texto |
| `suwayomi/` | Java, servidor de mangás e as extensões instaladas |
| `flaresolverr/` | FlareSolverr e o navegador dele, se você ativou as fontes com Cloudflare |
| `settings.json` | modelo do Kindle e preferências |

### Backup e troca de PC

Em **Biblioteca**, o botão **Backup** exporta um `.zip` com o banco, as capas e as configurações. O mesmo arquivo serve no Linux e no Windows. Os livros continuam com a mesma identidade, então reenviar ao Kindle substitui em vez de duplicar.

- **Fora do backup:** os livros gerados (dá para gerar de novo), as páginas de mangás e HQs, os originais importados (`locais/`; o texto deles está no banco, mas as imagens não: o livro sai com `[imagem]` no lugar até você importar o mesmo arquivo de novo) e o servidor de mangás com as extensões. No PC novo, instale o suporte a mangás e baixe os capítulos de novo antes de converter um quadrinho. Para não baixar de novo, copie também a pasta `comics/` do PC antigo, depois de restaurar. Para um quadrinho importado, basta importar os mesmos CBZ de novo: as páginas voltam para a obra.
- **Restaurar** troca a biblioteca inteira, não junta as duas. O app fecha e conclui a troca quando você abrir de novo.
- Antes da troca, a biblioteca atual é salva em `antes-da-restauracao-<data>.zip`, na pasta de dados. Para desfazer, restaure esse arquivo. Essas cópias não são apagadas sozinhas.

## Mangás, manhwas e HQs

Os sites de quadrinhos vêm das **extensões do Mihon** (o leitor de mangá do Android) mantidas pela comunidade [Project Nox](https://github.com/ProjectNox-org/manga-extensoes): mais de 160 fontes em português. O NovelShelf não reescreve essas fontes. Ele roda as extensões originais num servidor local, o [Suwayomi-Server](https://github.com/Suwayomi/Suwayomi-Server), e conversa com ele por uma API.

```
 Site ──▶ extensão do Mihon ──▶ Suwayomi (local, 127.0.0.1) ──GraphQL──▶ NovelShelf
                                                                          │
                                         corta, divide e ajusta as páginas │
                                                                          ▼
                                                     AZW3 de layout fixo ──▶ Kindle
```

### Como usar

1. Abra **Mangás e HQs** e clique em **Baixar e ativar**. Isso só acontece uma vez.
   - O app baixa o Java 21 (Temurin) e o Suwayomi, cerca de 235 MB, e confere o SHA-256 de cada arquivo.
2. Clique em **Fontes** e instale os sites que você usa. A lista mostra fontes em português.
   - Fontes só para adultos ficam escondidas até você marcar **Mostrar fontes adultas (+18)**.
3. Escolha a fonte e use **Buscar**, **Explorar** (populares) ou **Novidades**. A consulta vai ao site na hora.
4. Clique numa obra e em **Adicionar à biblioteca**.
5. Na **Biblioteca**:
   1. Use **Baixar** para trazer as páginas dos próximos capítulos para o PC.
   2. Use **Converter** para gerar o AZW3.
   3. Use **Enviar** para mandar ao Kindle.
6. Em mangá japonês, ligue **Leitura da direita para a esquerda**.

### Fontes que pedem login

Alguns sites só funcionam com conta. A fonte então avisa algo como "Faça login no WebView ou insira email e senha nas configurações".

**Configurar fonte** (quando a extensão aceita a conta, como a KuroMangas):

1. Abra a fonte e clique em **Configurar fonte**.
2. Preencha e-mail e senha e clique em **Salvar e recarregar a fonte**. A extensão faz o login sozinha.

A tela mostra todas as opções que a extensão oferece (chaves, listas, textos), não só o login. Campos de senha ficam mascarados.

**Entrar no site** (quando a extensão só aceita login pelo navegador):

1. Abra a fonte e clique em **Entrar no site**.
2. O site abre no seu navegador, dentro da WebView do servidor de mangás. Faça login.
3. Volte ao app e clique em **Populares**. A fonte passa a usar os cookies dessa sessão.

Na primeira vez o servidor baixa o navegador que ele usa (Chromium, cerca de 245 MB; ocupa uns 530 MB no disco). Ele só liga quando você pede o login e desliga quando o app fecha. Sites com verificação do Cloudflare costumam barrar esse navegador.

### Fontes com verificação do Cloudflare

Alguns sites só abrem depois de uma verificação de navegador. Em **Gerenciar fontes**, o cartão **Fontes com verificação do Cloudflare** instala o [FlareSolverr](https://github.com/FlareSolverr/FlareSolverr), que faz essa verificação com um Chrome próprio e entrega o resultado ao servidor de mangás.

- **Vem desligado.** Nada é baixado até você clicar em **Baixar e ativar** (263 MB no Linux, 378 MB no Windows; ocupa cerca de 750 MB no disco). Para desinstalar, desligue a opção, feche o app e apague a pasta `flaresolverr/`.
- **Linux:** precisa do programa **Xvfb** (`sudo apt install xvfb` no Ubuntu, Debian e Mint).
- **Só neste PC:** ele escuta em `127.0.0.1`, numa porta livre, e sobe e fecha junto com o app. Se o app morrer, ele e o Chrome dele também são encerrados.
- **Se ele falhar,** as fontes comuns continuam funcionando. O cartão mostra o erro e o botão **Tentar de novo**.
- **Sem hash fixo:** o SHA-256 do pacote é conferido, mas o FlareSolverr baixa sozinho o `chromedriver` do Google, e o app não tem como conferir esse arquivo. É a única exceção do projeto.
- **Não é garantia:** o Cloudflare muda com frequência, e um site pode continuar barrando.

### O servidor de mangás

- Ele sobe sozinho quando o NovelShelf abre (se o suporte a mangás estiver ativado) e fecha quando o app fecha.
- Ele escuta só em `127.0.0.1`, numa porta livre escolhida a cada abertura. Não tem interface web nem ícone na bandeja; a única página que ele serve é a WebView de login.
- Se o NovelShelf travar ou for morto, o servidor também morre:
  - **Linux:** um vigia ligado ao app encerra o Java quando o app some.
  - **Windows:** um *Job Object* faz o mesmo.
- Ele usa cerca de 500 MB de RAM enquanto o app está aberto.
- O NovelShelf abre uma cópia só. Abrir de novo traz a janela que já está aberta para a frente, em vez de subir um segundo servidor.

### Como as páginas são ajustadas ao Kindle

- **Corte de margens:** bordas brancas ou pretas uniformes saem, e o conteúdo ganha zoom.
- **Páginas duplas** (mais largas que altas) viram duas, na ordem de leitura. Com a leitura da direita para a esquerda ligada, a metade direita vem primeiro.
- **Webtoon** (manhwa/manhua em tira longa): a tira é juntada e fatiada no tamanho exato da tela. O corte procura uma faixa lisa entre quadros para não partir balões, e fatias totalmente em branco são descartadas.
- **Ajuste à tela:** cada página fica com o tamanho exato do modelo escolhido, na página **Kindle** ou em **Ajustar corte**. As páginas saem em tons de cinza.
  - Kindle 11ª geração (6", 1072×1448).
  - Kindle Paperwhite 11ª/12ª geração (6,8", 1236×1648).
- **Marcado como quadrinho:** o AZW3 informa ao Kindle que é quadrinho, sem margem e em retrato, com a resolução da tela. Assim o Kindle mostra a página inteira, sem reservar espaço no topo.
- **Ajuste por obra:** na biblioteca, **Ajustar corte** abre um preview das telas exatas do Kindle. Lá dá para escolher:
  - formato (páginas, tira contínua, faixas deitadas ou quadro a quadro);
  - margens (sozinho, sem corte ou manual, para dar zoom);
  - páginas duplas (dividir, manter ou girar);
  - no webtoon, quanto repetir no topo da tela seguinte e até onde procurar um espaço entre quadros;
  - nitidez e contraste para e-ink (ligado por padrão);
  - tons médios (gama).

  O ajuste fica salvo para aquela obra, e Converter e Enviar passam a usá-lo. Trocar o formato de uma obra já enviada muda o número de telas, e o marcador de leitura vai parar em outro ponto; o app avisa antes de salvar.
- **Faixas deitadas** (para HQ com letra pequena no Kindle de 6"): cada faixa de quadros vira uma tela para ler com o Kindle deitado, então a letra fica maior. O livro continua em pé, porque a imagem já vai girada; você escolhe o lado do giro. O corte é nos espaços lisos (brancos ou pretos) entre as faixas. Faixas baixas vizinhas dividem uma tela, e faixa alta demais vai em dois pedaços com sobra. Os dois limites são ajustáveis. Quando não há espaço reto entre as faixas (calha inclinada, quadro torto), o app procura os quadros um a um e corta entre as linhas de quadros. Se nem assim achar, a página vai em pedaços iguais com sobra. Página de um quadro só (splash) vai inteira. Dá para mostrar a página inteira antes dos pedaços. O app nunca escolhe esse modo sozinho.
- **Quadro a quadro** (Kindle em pé): cada quadro vira uma tela, na ordem de leitura (da direita para a esquerda em mangá). A letra fica 2 a 3 vezes maior, e a página rende mais telas. Quadro pequeno é ampliado no máximo 3 vezes para não borrar. Página de um quadro só vai inteira, e página em que o app não acha os quadros também vai inteira e entra na lista de suspeitas. O app nunca escolhe esse modo sozinho.
- **Corte manual:** nas faixas deitadas e no quadro a quadro, **Editar corte** (ou um clique no preview) abre o editor da página. A lista começa só com as páginas suspeitas: sem calha clara, com pedaço minúsculo, com pedaço gigante ou em que a IA de quadros ficou em dúvida. A barra do topo tem as formas: arraste uma para a página, ou clique nela para pôr no meio. No quadro a quadro, cada quadro é uma caixa verde, numerada na ordem de leitura (da direita para a esquerda em mangá): os quadros achados sozinhos já vêm como caixas, arraste a caixa para mover, as bordas e cantos para mudar o tamanho, e **▭ Quadro** cria uma nova. Cada caixa vira uma tela. Se a ordem sair errada, clique em **Definir ordem** e depois nos quadros, na sequência de leitura. Nas faixas deitadas, **― Linha** cria uma linha horizontal, e cada faixa entre duas linhas vira uma tela. Delete (ou **Apagar**) apaga a forma selecionada; Ctrl+Z desfaz e Ctrl+Y refaz enquanto o editor estiver aberto; ← → ou PgUp PgDn trocam de página. O ajuste é salvo na hora, por página e em fração da página, então vale para qualquer modelo de Kindle e continua depois de reconverter ou baixar de novo. **Voltar ao automático** apaga o ajuste da página. Remover a obra apaga o corte junto.
- **Não cortar balões de fala (IA local):** nas faixas deitadas e no quadro a quadro, uma chave por obra liga um modelo de IA que acha os balões e o texto da página. Nas faixas, o corte desvia do balão em vez de passar no meio dele. No quadro a quadro, o quadro cresce para incluir o balão que vaza para fora e o texto solto perto dele. O modelo roda no computador, sem internet, e leva cerca de 0,1 s por página; na primeira vez o app baixa 11 MB (detector da ogkalu, licença Apache-2.0) e confere o SHA-256. No editor, os balões achados aparecem tracejados em laranja. Corte manual não é mexido.
- **Achar quadros com IA local:** nas faixas deitadas e no quadro a quadro, outra chave por obra troca a busca pelas calhas por um modelo de IA treinado em HQ e mangá. Ele acha quadro colado, de borda escura e em página sem calha branca, onde a busca pelas calhas junta vários quadros num só. Arte que fica fora de todos os quadros achados vira um quadro extra, para nada sumir do livro; se o modelo não acha nenhum quadro, a página volta para as calhas. O modelo recebe a página colorida (acerta mais em página escura), roda no computador e leva cerca de 0,1 s por página; na primeira vez o app baixa 10 MB (YOLOv13n do projeto BDReader, licença Apache-2.0) e confere o SHA-256. No editor, os quadros achados viram as caixas editáveis.
- **Cache de páginas convertidas:** Converter e Enviar guardam cada página já ajustada na pasta da obra e reaproveitam na próxima vez, então capítulo novo só converte o que é novo. Editar as linhas de corte de uma página reconverte só aquela página. Salvar ajustes diferentes ou trocar o modelo do Kindle limpa o cache da obra. A tela **Ajustar corte** mostra o tamanho do cache e tem o botão **Limpar cache**. Remover a obra apaga o cache junto.
- **Formato:** o livro é um AZW3 de layout fixo (uma imagem por página, sumário por capítulo). Ele usa o mesmo ASIN e o mesmo nome de arquivo (`hq-<obra>.azw3`), então reenviar substitui o livro.

## Kindle: detalhes importantes

- **Formato.** O Kindle não lê EPUB copiado pelo cabo. O NovelShelf envia **AZW3**. O EPUB fica no PC como cópia universal.
- **Conexão.** Kindles antigos aparecem como **disco USB**. O Paperwhite de 11ª geração em diante usa **MTP**.
  - **Linux:** os dois funcionam. O MTP passa pelo `gvfs` (`gio`), o mesmo que o GNOME Arquivos usa. Se o Kindle não for encontrado, abra-o uma vez no gerenciador de arquivos e clique em **Procurar Kindle**.
  - **Windows:** disco USB e MTP, este pelo WPD, o mesmo que o Explorer usa. **O MTP no Windows está escrito, mas ainda não foi testado com um Kindle de verdade**; o [roteiro de teste](#testar-o-kindle-no-windows) está abaixo.
- **Substituição.** O arquivo no Kindle tem nome fixo por novel (`<fonte>-<slug>.azw3`, por exemplo `novelmania-overgeared.azw3`) e o mesmo ASIN em todas as versões, então reenviar troca o livro em vez de duplicar.
- **Capa.** Livros copiados pelo cabo não ganham capa da Amazon. O app grava a miniatura em `system/thumbnails/thumbnail_<ASIN>_EBOK_portrait.jpg`, o mesmo truque do Calibre. Se a pasta não estiver acessível (alguns modelos em MTP), o livro funciona normalmente, só que sem capa na grade.

### Testar o Kindle no Windows

Roteiro para quem tem um Kindle de 11ª geração (ou mais novo) e um PC com Windows. Use um livro de teste e tenha espaço livre para duas cópias dele no aparelho.

1. Feche o Calibre e outros programas que usam o Kindle. Conecte o cabo e desbloqueie a tela.
2. Abra o Explorer e veja como o Kindle aparece:
   - **Com letra de unidade** (por exemplo `E:`): é disco USB. Na página **Kindle**, o app deve mostrar "(USB)".
   - **Sem letra**, em "Este Computador", com "Internal Storage" dentro: é MTP. O app deve mostrar "(MTP)".
3. Envie um livro. Ele deve aparecer em `documents/NovelShelf`, sem nenhum arquivo `.part` ao lado.
4. Ejete pelo app, tire o cabo e abra o livro no Kindle. Em MTP o livro chega com o nome terminado em `.part` e é renomeado no fim: **confirme que ele aparece na biblioteca e abre**. Veja também se a capa apareceu.
5. Avance algumas páginas, conecte de novo, baixe mais um capítulo e reenvie. Deve continuar um livro só, na mesma posição de leitura.
6. Com um livro grande, tire o cabo no meio do envio. O app deve mostrar um erro e continuar aberto, e a versão antiga deve abrir no Kindle. Reconecte e envie outra vez.
7. Conecte com a tela bloqueada: o app pode não achar o Kindle. Desbloqueie e espere até 15 segundos, ou clique em **Procurar Kindle**.
8. Conecte um celular Android junto: ele não pode aparecer no app.

Se algo falhar, abra uma issue com o modelo, a versão do firmware, "USB" ou "MTP" e a mensagem de erro.

## Arquitetura

Solução .NET 10 em C#, com interface em [Avalonia](https://avaloniaui.net) e [FluentAvalonia](https://github.com/amwx/FluentAvalonia) (Fluent Design).

```
src/
├── NovelShelf.Core                 contratos, biblioteca SQLite, download, exportação
├── NovelShelf.Sources.NovelMania   fonte do Novel Mania
├── NovelShelf.Sources.Illusia      fonte do Illusia
├── NovelShelf.Ebook                escritores de EPUB 3 e AZW3 (KF8), sem dependências
├── NovelShelf.Comics               ajuste das páginas ao Kindle (SkiaSharp) e AZW3 de layout fixo
├── NovelShelf.Suwayomi             instala, sobe e conversa com o servidor de extensões do Mihon
├── NovelShelf.Devices              detecção do Kindle e envio (disco e MTP)
├── NovelShelf.Vision               detectores de balões e de quadros por IA (ONNX Runtime) e download dos modelos
└── NovelShelf.App                  interface (Avalonia + FluentAvalonia, MVVM)
tests/
├── NovelShelf.Tests                fontes, biblioteca, quadrinhos, Suwayomi, dispositivos
└── NovelShelf.Ebook.Tests          EPUB, AZW3 e páginas de quadrinho (inclui um leitor KF8 para validar a estrutura)
```

### Peças principais

| Peça | O que faz |
|---|---|
| `INovelSource` | Contrato de um site: buscar, ler a página da novel e ler um capítulo (texto + link do próximo). |
| `PoliteHttpClient` | HTTP com intervalo mínimo entre requisições e nova tentativa em `429`/`5xx`. |
| `ChapterHtmlSanitizer` | Limpa o HTML do capítulo e deixa só a formatação de texto (`p`, `em`, `strong`, títulos, listas), em XHTML válido. |
| `LibraryStore` | SQLite com novels, capítulos e o estado de envio ao Kindle. |
| `ChapterDownloader` | Baixa os próximos N capítulos a partir do último salvo. |
| `BookExporter` | Monta o EPUB e o AZW3 com ID estável. |
| `EpubWriter` | EPUB 3 com sumário (`nav` + `ncx`) e saída determinística. |
| `MobiBook` | Escritor AZW3/KF8: PalmDB, cabeçalhos MOBI/EXTH, esqueleto e fragmentos, NCX, FDST e capa. |
| `KindleLocator` / `KindleSender` | Acham o Kindle (disco, MTP via `gio` no Linux ou via WPD no Windows) e copiam o livro, substituindo o anterior. |
| `IComicProvider` | Contrato de quadrinhos: fontes, explorar/buscar, detalhes, capítulos e páginas. |
| `SuwayomiInstaller` / `SuwayomiServer` | Baixam Java e Suwayomi com checksum fixo, sobem o servidor em `127.0.0.1` e o encerram junto com o app. |
| `SuwayomiClient` | Cliente GraphQL do Suwayomi: repositório do Project Nox, extensões, opções e WebView de login das fontes e implementação do `IComicProvider`. |
| `ComicDownloader` | Baixa as páginas dos próximos capítulos para `comics/`. |
| `ComicPageProcessor` | Corta margens, divide páginas duplas, fatia webtoons, corta faixas deitadas e ajusta ao tamanho da tela. |
| `PanelDetector` | Acha os quadros da página sem IA: separa o desenho do fundo, segue as calhas a partir da borda e põe os quadros na ordem de leitura. |
| `ComicBookBuilder` / `ComicExporter` | Montam o AZW3 de layout fixo com uma imagem por página. |
| `ComicPageCache` | Guarda as páginas já convertidas de cada obra, separadas por ajuste e modelo do Kindle. |

### Fonte Novel Mania

- Lê só páginas HTML públicas. O `robots.txt` do site proíbe `/api/`, e o app respeita isso.
- Dados da novel vêm do JSON-LD (`schema.org/Book`) da página.
- O texto do capítulo vem de `.rich-text-content`, e o próximo capítulo do `<link rel="next">`.
- Há um intervalo de 1,5 s entre requisições.

### Fonte Illusia

- O site é WordPress com o tema Fictioneer. O `robots.txt` libera navegadores comuns e bloqueia só robôs de IA; o app lê apenas as páginas HTML públicas.
- A busca usa a pesquisa do site filtrada por histórias (`/?s=<termo>&post_type=fcn_story`).
- A página da história traz a lista completa de capítulos; o primeiro da lista é o ponto de partida.
- O texto vem de `#chapter-content`, e o próximo capítulo do botão "próximo" da navegação. As notas de rodapé do tradutor viram uma lista no fim do capítulo.
- Capítulos protegidos por senha não são baixados; o download para com um aviso.
- As capas são WebP; o app converte para JPEG antes de montar o livro.

### Escritor AZW3

`NovelShelf.Ebook/Mobi` é um porte para C# da biblioteca Go [leotaku/mobi](https://github.com/leotaku/mobi) (MIT), com quatro ajustes para seguir o que o Calibre gera:

- o fragmento de texto é inserido **dentro** do `<body>` do esqueleto, gerando XHTML válido;
- a geometria do índice de esqueleto é gravada duas vezes, como o leitor KF8 espera;
- caracteres UTF-8 partidos entre registros de 4096 bytes recebem o "multibyte overlap";
- o título no esqueleto é escapado para XML.

Os testes remontam o arquivo gerado com um leitor KF8 escrito no próprio projeto. Eles conferem o texto, as páginas XHTML, o sumário, os metadados EXTH e a capa.

## Rodar a partir do código

Requisitos: [.NET SDK 10](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/uesleinasch/novelshelf.git
cd novelshelf
dotnet run --project src/NovelShelf.App
```

Gerar o AppImage localmente (precisa de `squashfs-tools`; o runtime do AppImage é baixado do projeto [type2-runtime](https://github.com/AppImage/type2-runtime), ou passe um com `APPIMAGE_RUNTIME=/caminho/runtime-x86_64`):

```bash
./scripts/build-appimage.sh   # gera artifacts/NovelShelf-vX.Y.Z-<commit>-x86_64.AppImage
```

Testes:

```bash
dotnet test                                 # unitários
NOVELSHELF_LIVE=1 dotnet test               # inclui teste contra o site real
NOVELSHELF_DUMP_DIR=/tmp/azw3 dotnet test   # grava AZW3 de exemplo para inspecionar

# servidor de mangás de verdade: instala na pasta (se preciso), baixa um capítulo
# do HQ Now! e do Akaito, converte e grava os AZW3 e amostras das páginas
NOVELSHELF_SUWAYOMI_ROOT=/tmp/suwayomi NOVELSHELF_DUMP_DIR=/tmp/azw3 dotnet test

# FlareSolverr de verdade: instala na pasta (se preciso), abre uma página local e confere que nada sobra
NOVELSHELF_FLARESOLVERR_ROOT=/tmp/flaresolverr dotnet test
```

## Uso responsável

- O app é para **leitura pessoal**. Não redistribua os livros gerados: as traduções pertencem às equipes dos sites.
- Apoie os tradutores. O Novel Mania aceita doações pelo [tipa.ai](https://tipa.ai/novelmania), e o Illusia tem página de apoio no próprio site.
- Nos quadrinhos, apoie as scans e as editoras oficiais. As extensões são da comunidade Project Nox. O NovelShelf não distribui extensões; você escolhe e instala as que quiser.
- O app respeita o `robots.txt` e espaça as requisições para não sobrecarregar o site (no mínimo 1,5 s entre páginas do mesmo site). Não reduza esse intervalo.
- Se o site responder "muitas requisições" (HTTP 429), o app obedece: espera o tempo que o site pedir (ou 15 s, 30 s, 1 min, 2 min, 5 min), deixa aquele site mais devagar por um tempo e, se o bloqueio continuar, pausa as obras daquele site por 10 minutos e retoma sozinho. Na página **Downloads** aparece "Site pediu pausa" com o horário da próxima tentativa.
- Nos quadrinhos vale o mesmo: as páginas são baixadas com intervalo por fonte, e uma página que falhar (o servidor de mangás devolve 500 quando a fonte recusa) é tentada de novo com espera crescente, sem jogar fora as páginas já baixadas do capítulo. Se a fonte continuar recusando, a obra pausa e retoma sozinha.
- Este projeto não é afiliado ao Novel Mania, ao Illusia nem à Amazon. Kindle é marca da Amazon.

## Limitações conhecidas

- **Total de capítulos no Novel Mania.** A página da novel só lista o primeiro volume (o resto vem de uma API que o `robots.txt` do site bloqueia), então o app não mostra o total do site, só quantos capítulos você já baixou. O download não é afetado: ele segue o link "próximo capítulo" e passa por todos os volumes.
- **Windows + Kindle em MTP** (Paperwhite 11ª geração em diante) ainda não foi testado num aparelho real. Um envio em andamento por MTP não pode ser interrompido pelo app, e o Kindle precisa de espaço para a versão nova e a antiga ao mesmo tempo.
- O AZW3 ainda não foi testado em todos os modelos de Kindle. Se algo aparecer errado, abra uma issue com o modelo e a versão do firmware.
- O texto vai sem compressão PalmDoc. O arquivo fica maior, mas a leitura não muda.
- Imagens dentro dos capítulos de novel são descartadas. Só a capa é usada.
- Quadrinhos:
  - Cada obra vira **um** AZW3 com todos os capítulos baixados. Séries muito longas geram arquivos grandes, e a conversão refaz todas as páginas a cada envio.
  - Sites que exigem login ou que passam pelo Cloudflare podem não funcionar, mesmo com o FlareSolverr ligado.
  - O controle do servidor no Windows (Job Object) foi escrito, mas ainda não foi testado num Windows real.

## Roadmap

- [ ] Testar o MTP no Windows com um Kindle real
- [ ] Mais sites de novels
- [ ] Login e Cloudflare nas fontes de quadrinhos
- [ ] Compressão PalmDoc no AZW3

## Contribuir

Veja o [CONTRIBUTING.md](CONTRIBUTING.md), que traz o fluxo de branches (`main` → `production`), o padrão de commits, como lançar versão e como adicionar um site novo.

## Licença e créditos

- Código sob licença [MIT](LICENSE).
- Escritor AZW3 baseado em [leotaku/mobi](https://github.com/leotaku/mobi) (MIT). Detalhes em [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- Página de quadrinho no AZW3 inspirada no [kojirou](https://github.com/leotaku/kojirou) (MIT).
- O suporte a mangás baixa, na hora da ativação, o [Suwayomi-Server](https://github.com/Suwayomi/Suwayomi-Server) (MPL-2.0) e o [Eclipse Temurin](https://adoptium.net) 21 (GPLv2 com Classpath Exception). O [FlareSolverr](https://github.com/FlareSolverr/FlareSolverr) (MIT) só é baixado se você ativar as fontes com Cloudflare. As extensões do [Project Nox](https://github.com/ProjectNox-org/manga-extensoes) (AGPL-3.0) rodam dentro do Suwayomi, em outro processo.
- Referências do formato: [MobileRead Wiki (MOBI/KF8)](https://wiki.mobileread.com/wiki/KF8) e o código do [Calibre](https://github.com/kovidgoyal/calibre).
