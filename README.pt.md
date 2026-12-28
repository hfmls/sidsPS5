# sidsPS5

[English](README.md) · **Português**

App para Windows e Linux que mostra o homebrew que tens na tua PS5, diz o que está desatualizado e instala o que falta.

![Início](docs/home.pt.png)

- **Tudo numa só app.** Versões, instalações, payloads e ficheiros da consola, na mesma janela.
- **Portátil.** Um único executável, sem browser e sem deixar nada a correr quando fechas a app.
- **És tu que mandas.** Analisar só lê. Nada é enviado para a consola sem confirmares.
- **Seis idiomas.** English, Português, Español, Français, Deutsch e Italiano.
- **Código aberto.** Ideias, relatos de erros e pull requests são bem-vindos.

Precisas de uma PS5 que já corra homebrew. A app lê a consola por FTP, e o nexHEN e o etaHEN já trazem um servidor FTP. Se a tua consola ainda não tiver FTP, a app consegue enviar-lhe o nexHEN à mesma.

## Começar

1. Escolhe o ficheiro para o teu sistema na [última versão](https://github.com/hfmls/sidsPS5/releases/latest).
   - **Windows 10 ou 11** — coloca o [`sidsPS5.exe`](https://github.com/hfmls/sidsPS5/releases/latest/download/sidsPS5.exe) numa pasta só dele e abre-o.
   - **Linux** — usa [`sidsPS5-linux-x64.tar.gz`](https://github.com/hfmls/sidsPS5/releases/latest/download/sidsPS5-linux-x64.tar.gz) para Intel/AMD ou [`sidsPS5-linux-arm64.tar.gz`](https://github.com/hfmls/sidsPS5/releases/latest/download/sidsPS5-linux-arm64.tar.gz) para ARM64. Extrai o arquivo e executa o ficheiro `sidsPS5` que está lá dentro. Precisas de um ambiente gráfico com X11 ou XWayland, glibc, ICU e Tk 8.6. No Debian 12, podes instalar o Tk com `sudo apt install tk8.6`. O .NET já vem incluído.
2. Liga a PS5 e o PC à mesma rede.
3. Abre a app, carrega em **Ligar à PS5** e depois em **Procurar na rede**, ou escreve o IP da consola. Está na PS5, em Definições → Sistema → Software do sistema → Informações da consola.
4. O **Início** passa a mostrar o que precisa de atenção.

Na primeira vez, o Windows pode avisar que o editor é desconhecido, porque o ficheiro não está assinado. Carrega em **Mais informações** e depois em **Executar mesmo assim**.

Sem consola à mão, carrega em **Ver com dados de exemplo**. Nesse modo nada é enviado.

## Atualizar o sidsPS5

**Tens a 0.0.3 ou uma versão anterior?** Fecha a app e substitui o executável uma vez. Mantém a pasta de dados. Em Linux, extrai primeiro o arquivo.

As atualizações automáticas estão disponíveis desde a 0.0.4. A partir da 0.0.6, o sidsPS5 procura a última versão estável no GitHub ao abrir e enquanto está aberto, quando passa o intervalo definido (seis horas por defeito). Se a rede falhar, tenta novamente ao fim de 5 minutos, depois de 15 minutos e a seguir de hora a hora. Em Definições podes ver a última verificação bem-sucedida, o progresso do download ou a próxima tentativa.

O sidsPS5 descarrega o ficheiro para o teu sistema e confirma o tamanho e o SHA-256 indicados pelo GitHub. Guarda a app numa pasta com permissão de escrita. No Windows, fica uma cópia da versão anterior com o sufixo `.sids.old`. Em Linux, a troca do executável acontece ao fechar a app. A versão nova fica ativa na abertura seguinte, sem interromper transferências. Nessa altura aparece um resumo das novidades.

Em **Definições**, podes mudar o intervalo, desligar **Atualizar o sidsPS5 automaticamente** ou escolher **Atualizar agora**. Atualizar a app no computador deixa a consola intacta.

## Favoritos, alterações e limpeza

- **Ferramentas** — Escolhe uma ferramenta e usa a estrela ou **Adicionar aos favoritos** para a fixar no topo. Carrega outra vez para a retirar.
- **Ficheiros** — Abre uma pasta e usa a estrela ou o menu **Favoritos** para a guardar ou saltar para outra. Cada IP de consola tem os seus atalhos.
- **Início → O que mudou** — Compara duas análises completas seguidas da mesma consola. Vê o que apareceu ou deixou de aparecer, mudanças de versão e alterações no tamanho dos payloads. Desligar um disco pode fazer desaparecer itens da análise.
- **Definições → Limpar downloads antigos…** — Revê os nomes dos ficheiros e o espaço a recuperar antes de confirmares. A limpeza só remove versões antigas que o sidsPS5 registou neste computador. Mantém as versões atuais, as cópias de segurança em ZIP e todos os ficheiros da consola.

## Atalhos para o dia a dia

- **Ferramentas → Ignorar esta versão** retira uma atualização dos avisos e das atualizações em conjunto. A versão seguinte volta a aparecer automaticamente.
- Em **Ficheiros**, usa Ctrl+F para pesquisar na pasta aberta e o menu de favoritos para voltar às cinco últimas pastas de cada consola. O espaço livre aparece quando o servidor FTP o indica.
- **Ficheiros → Configurações…** guarda os ficheiros de configuração da pasta aberta num ZIP no computador. Abre a mesma pasta para repor e revê a lista antes de substituir ficheiros. Guarda o ZIP em segurança porque pode conter dados privados.
- **Definições → Modo offline** permite consultar o catálogo e a última análise sem procurar atualizações ou contactar a consola. Também podes ativar avisos de fim de transferência com a app minimizada. Em Linux, a app usa `notify-send` quando disponível.
- **Exportar preferências…** guarda definições, favoritos, versões ignoradas e perfis com nome, incluindo IPs. Exclui as credenciais FTP e o token do GitHub. A importação mantém os perfis existentes com o mesmo nome.

A cópia abrange ficheiros INI, CFG, CONF, JSON, TOML, XML, YAML, YML e properties diretamente na pasta de uma app em `/data`, `/user/data` ou num disco externo. Exclui ficheiros ocultos, metadados da app e subpastas. Os limites são 100 ficheiros, 2 MiB por ficheiro e 16 MiB no total.

## Instalar um ZIP de homebrew

Em **Ferramentas → Instalar ZIP…**, escolhe um arquivo. Para o ORION Media Center, também podes verificar as versões e escolher o ORION no catálogo. Confirma o destino antes de enviar. Com o ShadowMount+ ativo, a app deve aparecer no menu da PS5.

O ZIP deve conter uma só app com um ID do tipo `PPSA12345`, `eboot.bin` e `sce_sys/param.json`. Os ficheiros também podem estar na raiz do ZIP. O limite é de 20 000 entradas e 2 GiB após a extração. O instalador verifica o espaço livre na consola quando o servidor FTP o indica.

Ao atualizar, os ficheiros com o mesmo nome são substituídos e os restantes ficam como estão. **Repor ZIP anterior** reinstala a versão anterior descarregada do catálogo, quando disponível. As definições e os ficheiros acrescentados pela versão mais recente mantêm-se.

## Gerir várias consolas

Em **A minha PS5 → Guardar perfil…**, dá um nome à ligação. Escolhe um perfil e carrega em **Ligar** para analisar essa consola. Se houver várias atualizações disponíveis, podes confirmá-las em conjunto no **Início**. Lê a lista e os avisos antes de confirmares. Cada resultado fica no histórico.

## Ecrãs

| Ecrã | Para quê |
|---|---|
| **Início** | O que falta ou está desatualizado, com o botão para resolver |
| **Ferramentas** | Todas as ferramentas do catálogo: estado, versão, novidades e instalação |
| **A minha PS5** | O que foi encontrado na consola e a ligação a ela |
| **Ficheiros** | Ver as pastas da consola, enviar e descarregar ficheiros ou pastas inteiras, criar, mudar o nome, mover e apagar, correr um `.elf` ou instalar um `.pkg` ou `.zip` de homebrew que já lá esteja |
| **Enviar payload** | Enviar um `.elf` ou `.bin` teu e ver os últimos envios |
| **Definições** | Idioma, firmware, verificação de versões e relatório |

![Ferramentas](docs/tools.pt.png)

## O que podes esperar

- **Cada payload vai para a porta certa.** Os `.elf` vão para a 9021 ou, se ela estiver fechada, para a 9020. Os `.bin` vão para a 9020 e só vão para a 9021 se forem mesmo ficheiros ELF.
- **Cada envio por FTP é confirmado.** O tamanho do ficheiro na consola é comparado com o original.
- **Se a ligação FTP cair**, a app pode retomar a transferência uma vez durante a mesma operação em servidores que aceitem `REST`. Uma transferência cancelada nunca recomeça sozinha.
- **Nada é substituído de surpresa.** Antes de enviar, a app avisa se alguma coisa vai ser substituída. Mudar o nome e mover nunca substituem nada, e apagar mostra quanto está lá dentro antes de confirmares.
- **Os payloads correm até reiniciares a consola.** Atualizar um payload envia a versão nova, mas não substitui uma cópia antiga guardada na consola, por exemplo no Payload Manager. Quando a app encontra uma, diz-te onde a atualizar.
- **«Desatualizado» só aparece com provas.** Quando não dá para ler a versão instalada, a app diz isso.
- **O firmware conta.** Indica o teu nas Definições para veres que exploits o suportam.

## Os teus dados

As definições, perfis, histórico, última análise e ficheiros descarregados ficam no teu PC. No Windows, ficam na pasta `userdata` ao lado do `.exe` ou em `%LOCALAPPDATA%\sidsPS5` se essa pasta for só de leitura. No Linux, ficam em `$XDG_DATA_HOME/sidsPS5`, normalmente `~/.local/share/sidsPS5`.

A palavra-passe do FTP e o token do GitHub (opcional) ficam lá guardados sem cifra.

Os relatórios são anónimos por defeito. Mostram versões numéricas e o estado das ferramentas do catálogo. Se desligares **Relatório anónimo**, aparecem o IP local, outras apps instaladas e ferramentas do PC. Revê o texto antes de o partilhares.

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

No Windows, a app usa WPF sobre o .NET Framework 4.8. No Linux, usa Tk 8.6 e a mesma lógica em C# sobre o .NET 10. O catálogo no Linux exclui os programas de Windows. Com o SDK do .NET 10 e Python 3, corre `python3 linux/build.py` para gerar os dois arquivos Linux. Para testar a interface com dados de exemplo num computador Linux com ambiente gráfico, corre `./sidsPS5 --self-test` na pasta extraída.

## Contribuir

Ideias, relatos de erros e pull requests são bem-vindos. O [CONTRIBUTING.md](CONTRIBUTING.md) explica como fazer e o [CHANGELOG.md](CHANGELOG.md) diz o que mudou em cada versão (ambos em inglês).

## Licença

© 2026 hfmls. O sidsPS5 é software livre, com a [GNU General Public License v3.0](LICENSE): podes usá-lo, alterá-lo e partilhá-lo, desde que as versões que partilhares mantenham a mesma licença e tragam o código. Não tem qualquer garantia.

Este projeto não tem ligação à Sony Interactive Entertainment. PlayStation e PS5 são marcas dela. Cada ferramenta do catálogo pertence aos seus autores: segue as instruções e os avisos deles.
