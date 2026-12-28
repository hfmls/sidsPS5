# sidsPS5

[English](README.md) · **Português**

App pequena para Windows que mostra o homebrew que tens na tua PS5, diz o que está desatualizado e instala o que falta.

![Início](docs/home.pt.png)

- **Tudo numa só app.** Versões, instalações, payloads e ficheiros da consola, na mesma janela.
- **Um só ficheiro.** Não precisa de instalação nem de browser e não deixa nada a correr em segundo plano. Funciona no Windows 10 e no Windows 11.
- **És tu que mandas.** Analisar só lê. Nada é enviado para a consola sem confirmares.
- **Seis idiomas.** English, Português, Español, Français, Deutsch e Italiano.
- **Código aberto.** Ideias, relatos de erros e pull requests são bem-vindos.

Precisas de uma PS5 que já corra homebrew. A app lê a consola por FTP, e o nexHEN e o etaHEN já trazem um servidor FTP. Se a tua consola ainda não tiver FTP, a app consegue enviar-lhe o nexHEN à mesma.

## Começar

1. Descarrega o `sidsPS5.exe` da [última versão](https://github.com/hfmls/sidsPS5/releases/latest) e põe-no numa pasta só dele: os dados ficam ao lado.
2. Liga a PS5 e o PC à mesma rede.
3. Abre a app, carrega em **Ligar à PS5** e depois em **Procurar na rede**, ou escreve o IP da consola. Está na PS5, em Definições → Sistema → Software do sistema → Informações da consola.
4. O **Início** passa a mostrar o que precisa de atenção.

Na primeira vez, o Windows pode avisar que o editor é desconhecido, porque o ficheiro não está assinado. Carrega em **Mais informações** e depois em **Executar mesmo assim**.

Sem consola à mão, carrega em **Ver com dados de exemplo**. Nesse modo nada é enviado.

## Ecrãs

| Ecrã | Para quê |
|---|---|
| **Início** | O que falta ou está desatualizado, com o botão para resolver |
| **Ferramentas** | Todas as ferramentas do catálogo: estado, versão, novidades e instalação |
| **A minha PS5** | O que foi encontrado na consola e a ligação a ela |
| **Ficheiros** | Ver as pastas da consola, enviar e descarregar ficheiros ou pastas inteiras, criar, mudar o nome, mover e apagar, e correr um `.elf` ou instalar um `.pkg` que já lá esteja |
| **Enviar payload** | Enviar um `.elf` ou `.bin` teu e ver os últimos envios |
| **Definições** | Idioma, firmware, verificação de versões e relatório |

![Ferramentas](docs/tools.pt.png)

## O que podes esperar

- **Cada payload vai para a porta certa.** Os `.elf` vão para a 9021 ou, se ela estiver fechada, para a 9020. Os `.bin` vão para a 9020 e só vão para a 9021 se forem mesmo ficheiros ELF.
- **Cada envio por FTP é confirmado.** O tamanho do ficheiro na consola é comparado com o original.
- **Nada é substituído de surpresa.** Antes de enviar, a app avisa se alguma coisa vai ser substituída. Mudar o nome e mover nunca substituem nada, e apagar mostra quanto está lá dentro antes de confirmares.
- **Os payloads correm até reiniciares a consola.** Atualizar um payload envia a versão nova, mas não substitui uma cópia antiga guardada na consola, por exemplo no Payload Manager. Quando a app encontra uma, diz-te onde a atualizar.
- **«Desatualizado» só aparece com provas.** Quando não dá para ler a versão instalada, a app diz isso.
- **O firmware conta.** Indica o teu nas Definições para veres que exploits o suportam.

## Os teus dados

Fica tudo no teu PC, na pasta `userdata`, ao lado do `.exe`: definições, histórico, última análise e ficheiros descarregados. Se não for possível escrever nessa pasta, a app usa `%LOCALAPPDATA%\sidsPS5`.

A palavra-passe do FTP e o token do GitHub (opcional) ficam lá guardados sem cifra.

A app só contacta a tua PS5, o GitHub e o PKG-Zone, de onde vêm as versões e os downloads. **Procurar na rede** experimenta também os outros aparelhos da tua rede local, para encontrar a PS5.

## Compilar

Precisas do [SDK do .NET](https://dotnet.microsoft.com/download).

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1            # compila, testa e atualiza dist\sidsPS5.exe
powershell -ExecutionPolicy Bypass -File build.ps1 -NoTests   # o mesmo, sem os testes
```

| Pasta | Conteúdo |
|---|---|
| `src\Assets\catalog.json` | As ferramentas: repositório, ficheiro a descarregar, nomes na consola |
| `src\Assets\lang\` | Um ficheiro de tradução por idioma |
| `src\Core\` | A lógica, sem interface: rede, FTP, análise, versões e instalação |
| `src\Views\` | Um ficheiro por ecrã |
| `tests\` | Testes automáticos, com uma PS5 simulada |

A app é C# com WPF sobre o .NET Framework 4.8, que já vem com o Windows, e não usa bibliotecas externas.

## Contribuir

Ideias, relatos de erros e pull requests são bem-vindos. O [CONTRIBUTING.md](CONTRIBUTING.md) explica como fazer e o [CHANGELOG.md](CHANGELOG.md) diz o que mudou em cada versão (ambos em inglês).

## Licença

© 2026 hfmls. O sidsPS5 é software livre, com a [GNU General Public License v3.0](LICENSE): podes usá-lo, alterá-lo e partilhá-lo, desde que as versões que partilhares mantenham a mesma licença e tragam o código. Não tem qualquer garantia.

Este projeto não tem ligação à Sony Interactive Entertainment. PlayStation e PS5 são marcas dela. Cada ferramenta do catálogo pertence aos seus autores: segue as instruções e os avisos deles.
