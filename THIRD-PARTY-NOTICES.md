# Third-party notices

## leotaku/mobi

`src/NovelShelf.Ebook/Mobi` is a C# port of https://github.com/leotaku/mobi (commit bf3c8d0), with changes to match Calibre's KF8 output (fragment insert position inside `<body>`, repeated skeleton geometry, multibyte overlap in text records, escaped skeleton title).

```
MIT License

Copyright (c) 2020-2026 Leo Gaskin

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

```

---

## kojirou

O formato das páginas de quadrinho no AZW3 (um bloco de texto escondido seguido de uma imagem por página, com layout fixo) segue o que o [kojirou](https://github.com/leotaku/kojirou) gera. Nenhum código foi copiado. O kojirou é distribuído sob a licença MIT, Copyright (c) Leo Gaskin.

## Leitura de PDF

Estes componentes vão no pacote do app e transformam as páginas de um PDF em imagens ou extraem o texto delas.

| Componente | Licença | Origem |
|---|---|---|
| PDFtoImage 5.2.1 (David Sungaila) | MIT | https://github.com/sungaila/PDFtoImage |
| PdfPig 0.1.16 (UglyToad) | Apache-2.0 | https://github.com/UglyToad/PdfPig |
| PDFium 147.0.7690, compilado por Benoît Blanchon (bblanchon.PDFium) | Apache-2.0 | https://github.com/bblanchon/pdfium-binaries |

## Leitura de CBR

O [SharpCompress](https://github.com/adamhathcock/sharpcompress) 0.50.12 (Adam Hathcock, MIT) vai no pacote do app e lê os quadrinhos em RAR.

O código de RAR dele vem do junrar e do UnRAR, de Alexander Roshal, e mantém a restrição da licença do UnRAR. O NovelShelf só lê arquivos RAR; não cria nenhum. O parágrafo que a licença pede para reproduzir:

> UnRAR source code may be used in any software to handle RAR archives without limitations free of charge, but cannot be used to develop RAR (WinRAR) compatible archiver and to re-create RAR compression algorithm, which is proprietary. Distribution of modified UnRAR source code in separate form or as a part of other software is permitted, provided that full text of this paragraph, starting from "UnRAR source code" words, is included in license, or in documentation if license is not available, and in source code comments of resulting package.

## Leitura de DOCX

O [Mammoth](https://github.com/mwilliamson/dotnet-mammoth) 1.13.0 (Michael Williamson, BSD-2-Clause) vai no pacote do app e converte o DOCX em HTML.

```
Copyright (c) 2015, Michael Williamson
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met: 

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer. 
2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution. 

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Kindle por MTP no Windows

O [MediaDevices](https://github.com/Bassman2/MediaDevices) 2.0.0 (Ralf Beckers, MIT) vai no pacote do app e só é usado no Windows.

```
MIT License

Copyright (c) 2017 - 2023 Ralf Beckers

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Componentes baixados em tempo de execução

Estes programas **não** fazem parte do NovelShelf nem dos pacotes de release. Eles são baixados dos sites oficiais quando o usuário ativa o suporte a mangás, as fontes com Cloudflare ou a opção de não cortar balões, e o SHA-256 de cada arquivo é conferido. A exceção é o chromedriver, que o próprio FlareSolverr baixa.

| Componente | Licença | Origem |
|---|---|---|
| Suwayomi-Server | MPL-2.0 | https://github.com/Suwayomi/Suwayomi-Server |
| Eclipse Temurin JRE 21 | GPLv2 com Classpath Exception | https://adoptium.net |
| FlareSolverr 3.5.2 (com Chromium no pacote) | MIT (Chromium: BSD-3-Clause e outras) | https://github.com/FlareSolverr/FlareSolverr |
| chromedriver (baixado pelo FlareSolverr) | BSD-3-Clause | https://googlechromelabs.github.io/chrome-for-testing/ |
| Extensões do Project Nox (instaladas pelo usuário) | AGPL-3.0 | https://github.com/ProjectNox-org/manga-extensoes |
| Detector de balões e texto `detector-v4-s_int8.onnx` (ogkalu/comic-text-and-bubble-detector) | Apache-2.0 | https://huggingface.co/ogkalu/comic-text-and-bubble-detector |
| Detector de quadros `yolo13n_panel-bubble_det_640_op18.onnx` (Gunnm92/comic-panel-bubble-detection-yolo13n, projeto BDReader) | Apache-2.0 | https://huggingface.co/Gunnm92/comic-panel-bubble-detection-yolo13n |

Os detectores de balões e de quadros rodam no próprio computador pelo ONNX Runtime (MIT, Microsoft), que vai no pacote do app.

As extensões rodam dentro do Suwayomi, num processo separado. O NovelShelf conversa com ele por HTTP em `127.0.0.1` e não incorpora o código delas.
