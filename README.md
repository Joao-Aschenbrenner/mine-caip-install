# Caiporas Client Installer

**Minecraft:** 1.21.1 · **Fabric Loader:** 0.16.10

O Caiporas Installer é o gerenciador de instalação e atualização do modpack. Ele prepara o Fabric, sincroniza os mods e abre o Minecraft Launcher oficial.

## Instalação única

1. Baixe o instalador oficial:
   [CaiporasInstaller.exe](https://github.com/Joao-Aschenbrenner/mine-caip-install/releases/latest/download/CaiporasInstaller.exe)
2. Execute o arquivo. Se o Windows exibir um aviso, confira a origem e escolha **Mais informações → Executar assim mesmo**.
3. Se o endereço não vier preenchido pelo convite, informe o endereço atual do servidor na primeira execução.
4. Se o Fabric ainda não estiver instalado, o gerenciador oferece o instalador oficial. Escolha Minecraft **1.21.1**, Loader **0.16.10** e **Install Client**.

Código-fonte público: <https://github.com/Joao-Aschenbrenner/mine-caip-install>

## Uso depois da instalação

Abra o `CaiporasInstaller.exe` sempre que for jogar. Toda execução consulta o manifesto público e verifica os arquivos por **tamanho, SHA-256 e ID Fabric**.

O menu oferece:

- **Jogar** — sincroniza o pacote e abre o Minecraft Launcher oficial. Se o Launcher não iniciar o jogo sozinho, selecione o perfil `fabric-loader-1.21.1` e clique em **Jogar** nele.
- **Verificar/atualizar** — repete a consulta e a sincronização sem abrir o Launcher.
- **Shaders (opcional)** — instala ou valida o shader publicado como opcional.
- **Sair**.

Quando já estiver tudo atualizado, nenhum mod é baixado novamente. Quando houver mudança, somente os artefatos necessários são substituídos. **Não é preciso baixar outro instalador a cada atualização de mods ou de texto.**

## Segurança dos arquivos e mods pessoais

- Downloads usam arquivos `.part` e só entram na pasta após validação.
- Versões antigas e duplicados de mods administrados vão para `%APPDATA%\.minecraft\caiporas-backup`.
- Mods pessoais/desconhecidos não são apagados.
- Arquivos `.disabled` são preservados e continuam desativados.
- O recibo local e o último manifesto válido ficam em `%APPDATA%\.minecraft\caiporas`.
- Se a internet ou o manifesto estiver indisponível, o gerenciador avisa e permite jogar com o último pacote local completo. Se o pacote estiver incompleto ou corrompido, a ação **Jogar** fica bloqueada até a correção.

O manifesto público é [`client-mods.json`](client-mods.json). Ele contém revisão, versões compatíveis, URLs oficiais, tamanhos e hashes; o executável contém apenas uma cópia de contingência para a primeira instalação.

## Entrar no servidor

1. Abra o gerenciador e escolha **Jogar**.
2. No Launcher oficial, entre no perfil `fabric-loader-1.21.1` se necessário.
3. Em **Multiplayer**, adicione o servidor com o endereço informado no convite atual.
4. Entre e divirta-se.

## Problemas comuns

### Download ou hash inválido

O gerenciador não substitui uma versão válida por um arquivo incompleto. Use **Verificar/atualizar** novamente quando a conexão estiver estável.

### Pacote incompleto

Revise os mods listados como falha. A ação Jogar só é liberada quando todos os arquivos administrados passam na validação ou estão conscientemente desativados.

### Fabric não encontrado

Instale pelo instalador oficial do Fabric ou repita a opção oferecida pelo gerenciador. Não use OptiFine/OptiFabric com este pacote.

## Compilar e testar

O instalador usa somente o .NET Framework incluído no Windows, sem dependência de runtime moderno.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
powershell -ExecutionPolicy Bypass -File tests\run-tests.ps1
```

Os testes criam diretórios temporários próprios e não abrem o Launcher nem alteram a instalação real do Minecraft.
