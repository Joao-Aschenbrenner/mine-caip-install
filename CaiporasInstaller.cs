using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// Caiporas Installer
///
/// Prepara o Minecraft de um amigo para entrar no servidor: confere o Fabric
/// Loader, baixa os mods e baixa os shaders.
///
/// A lista publica e a copia de contingencia usam o mesmo client-mods.json.
/// O build embute esse arquivo no executavel, sem uma segunda lista de mods.
/// </summary>
public partial class CaiporasInstaller
{
    [DllImport("kernel32.dll")]
    static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    const int SW_HIDE = 0;

    const string ManifestUrl =
        "https://raw.githubusercontent.com/Joao-Aschenbrenner/mine-caip-install/main/client-mods.json";

    internal const string ManifestResourceName = "CaiporasInstaller.client-mods.json";

    const string FabricInstallerUrl =
        "https://maven.fabricmc.net/net/fabricmc/fabric-installer/1.0.1/fabric-installer-1.0.1.exe";

    internal class Mod
    {
        public string Id = "";
        public string Version = "";
        public string File = "";
        public string Url = "";
        public long Size;
        public string Sha256 = "";
    }

    internal class Manifest
    {
        public string MinecraftVersion = "1.21.1";
        public string FabricLoaderVersion = "0.16.10";
        public string ProfileName = "fabric-loader-1.21.1";
        public List<Mod> Mods = new List<Mod>();
        public Mod Shaders;
        public bool FromNetwork;
        public string RawJson = "";
        public string Revision = "";
        public string PayloadRevision = "";
        public long SchemaVersion = 1;
    }

    internal class ModInstallSummary
    {
        public int Installed;
        public int Kept;
        public int Quarantined;
        public int Disabled;
        public List<string> FailedMods = new List<string>();
    }

    static void RunLegacyInteractiveSetup(string[] args)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

        string serverAddress = "";
        bool hide = false;

        foreach (string argument in args)
        {
            string value = argument.Trim();
            if (value.StartsWith("/hide") || value == "--hide")
            {
                hide = true;
            }
            else if (!value.StartsWith("/") && !value.StartsWith("--") && serverAddress == "")
            {
                serverAddress = value;
            }
        }

        if (hide)
        {
            ShowWindow(GetConsoleWindow(), SW_HIDE);
        }

        Console.WriteLine();
        Console.WriteLine("=== Caiporas Installer ===");
        Console.WriteLine("Preparando o Minecraft para o servidor Caiporas.");
        Console.WriteLine();

        string mcDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            ".minecraft"
        );
        string modsDir = Path.Combine(mcDir, "mods");
        string shadersDir = Path.Combine(mcDir, "shaderpacks");
        string backupDir = Path.Combine(
            mcDir,
            "caiporas-backup",
            DateTime.Now.ToString("yyyyMMdd-HHmmss")
        );
        Directory.CreateDirectory(modsDir);
        Directory.CreateDirectory(shadersDir);

        // ------------------------------------------------------------------
        // A lista de mods
        // ------------------------------------------------------------------
        Console.WriteLine("[1/4] Lendo a lista de mods...");
        Manifest manifest = LoadManifest();
        if (manifest.FromNetwork)
        {
            Console.WriteLine("      Lista atualizada do repositorio.");
        }
        else
        {
            Console.WriteLine("      Sem acesso a lista online. Usando a copia embutida.");
        }
        Console.WriteLine();

        // ------------------------------------------------------------------
        // O Fabric Loader
        // ------------------------------------------------------------------
        Console.WriteLine("[2/4] Verificando o Fabric Loader...");
        if (HasFabricProfile(mcDir, manifest.MinecraftVersion, manifest.FabricLoaderVersion))
        {
            Console.WriteLine("      Fabric Loader " + manifest.FabricLoaderVersion + " encontrado.");
        }
        else
        {
            Console.WriteLine(
                "      Fabric Loader " + manifest.FabricLoaderVersion + " para o Minecraft "
                + manifest.MinecraftVersion + " nao encontrado."
            );
            Console.WriteLine("      Deseja instalar agora? (S/N): ");
            ConsoleKeyInfo key = Console.ReadKey();
            Console.WriteLine();
            if (key.Key == ConsoleKey.S || key.Key == ConsoleKey.Enter)
            {
                InstallFabric(manifest.MinecraftVersion, manifest.FabricLoaderVersion);
            }
            else
            {
                Console.WriteLine("      Instale o Fabric Loader antes de jogar.");
                Console.WriteLine();
            }
        }
        Console.WriteLine();

        // ------------------------------------------------------------------
        // Os mods
        // ------------------------------------------------------------------
        Console.WriteLine("[3/4] Verificando os mods...");
        ModInstallSummary result = InstallMods(manifest, modsDir, backupDir);

        Console.WriteLine();
        Console.WriteLine(
            "      " + result.Installed + " baixados, " + result.Kept + " validados, "
            + result.Quarantined + " em backup, " + result.Disabled + " desativados, "
            + result.FailedMods.Count + " com falha."
        );

        if (result.Quarantined > 0)
        {
            Console.WriteLine("      Versoes antigas preservadas em: " + backupDir);
        }

        if (result.Disabled > 0)
        {
            Console.WriteLine("      Arquivos .disabled foram preservados e continuam desativados.");
        }

        if (result.FailedMods.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("      Nao foi possivel baixar:");
            foreach (string failed in result.FailedMods)
            {
                Console.WriteLine("        - " + failed);
            }
            Console.WriteLine();
            Console.WriteLine("      O servidor de arquivos estava instavel. Rode o instalador de novo");
            Console.WriteLine("      para tentar pegar o que faltou. Versoes antigas validas foram");
            Console.WriteLine("      preservadas quando o download nao pode ser concluido.");
        }
        Console.WriteLine();

        // ------------------------------------------------------------------
        // Os shaders
        // ------------------------------------------------------------------
        Console.WriteLine("[4/4] Shaders (opcional)...");
        if (manifest.Shaders != null)
        {
            string shaderPath = Path.Combine(shadersDir, manifest.Shaders.File);
            if (IsValidArtifact(manifest.Shaders, shaderPath, false))
            {
                Console.WriteLine("      Complementar Unbound ja esta instalado e validado.");
            }
            else
            {
                Console.WriteLine("      Baixar os shaders Complementar Unbound? (S/N): ");
                ConsoleKeyInfo key = Console.ReadKey();
                Console.WriteLine();
                if (key.Key == ConsoleKey.S)
                {
                    Console.Write("      Baixando... ");
                    string temporary = DownloadArtifactToTemporary(manifest.Shaders, shaderPath, false, 4);
                    if (temporary != null && CommitArtifact(temporary, shaderPath, new List<string>(), backupDir))
                    {
                        Console.WriteLine("OK");
                    }
                    else
                    {
                        Console.WriteLine("ERRO - baixe em https://modrinth.com/shader/complementary-unbound");
                    }
                }
            }
        }
        Console.WriteLine();

        // ------------------------------------------------------------------
        // O endereco do servidor
        // ------------------------------------------------------------------
        if (serverAddress == "")
        {
            Console.WriteLine("Digite o endereco do servidor: ");
            serverAddress = Console.ReadLine();
            serverAddress = (serverAddress ?? "").Trim();
        }

        // ------------------------------------------------------------------
        // O que fazer agora
        // ------------------------------------------------------------------
        Console.WriteLine();
        Console.WriteLine("=== Instalacao concluida! ===");
        Console.WriteLine();
        Console.WriteLine("  1. Abra o Minecraft Launcher");
        Console.WriteLine("  2. Escolha o perfil \"" + manifest.ProfileName + "\"");
        Console.WriteLine("  3. Clique em Play");
        Console.WriteLine("  4. No jogo: Multiplayer > Add Server");
        if (serverAddress != "")
        {
            Console.WriteLine("  5. Endereco: " + serverAddress);
        }
        Console.WriteLine();
        Console.WriteLine("  Se usar shaders: Opcoes > Video Settings > Shaders > ComplementarUnbound");
        Console.WriteLine();
        Console.WriteLine("Pressione ENTER para sair...");
        Console.ReadLine();
    }

    /// <summary>
    /// Procura o perfil do Fabric Loader declarado no manifesto.
    /// </summary>
    internal static bool HasFabricProfile(string mcDir, string minecraftVersion, string loaderVersion)
    {
        string profileDir = Path.Combine(
            mcDir,
            "versions",
            "fabric-loader-" + loaderVersion + "-" + minecraftVersion
        );
        return Directory.Exists(profileDir)
            && File.Exists(Path.Combine(profileDir, Path.GetFileName(profileDir) + ".json"));
    }

    /// <summary>
    /// Baixa e abre o instalador oficial do Fabric em um diretorio exclusivo.
    /// </summary>
    static void InstallFabric(string minecraftVersion, string loaderVersion)
    {
        string installerDir = Path.Combine(
            Path.GetTempPath(),
            "caiporas-fabric-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(installerDir);
        string installerPath = Path.Combine(installerDir, "fabric-installer.exe");

        Console.WriteLine("      Baixando o Fabric Installer...");
        if (!Download(FabricInstallerUrl, installerPath))
        {
            Console.WriteLine("      Nao foi possivel baixar o instalador.");
            Console.WriteLine("      Baixe em " + FabricInstallerUrl);
            return;
        }

        Console.WriteLine();
        Console.WriteLine("      Na janela do Fabric Installer:");
        Console.WriteLine("        - selecione a versao do jogo: " + minecraftVersion);
        Console.WriteLine("        - selecione o Loader: " + loaderVersion);
        Console.WriteLine("        - clique em Install Client");
        Console.WriteLine("        - feche a janela");
        Console.WriteLine();
        ProcessStartInfo startInfo = new ProcessStartInfo
        {
            FileName = installerPath,
            WorkingDirectory = installerDir,
            UseShellExecute = false
        };
        Process.Start(startInfo);
        Console.WriteLine("      Pressione ENTER aqui quando terminar...");
        Console.ReadLine();
    }

    /// <summary>
    /// Instala os IDs administrados sem tocar nos mods de outras origens.
    /// </summary>
    internal static ModInstallSummary InstallMods(Manifest manifest, string modsDir, string backupDir, int attempts = 4)
    {
        ModInstallSummary result = new ModInstallSummary();
        Dictionary<string, List<string>> activeById = InventoryMods(modsDir);

        for (int i = 0; i < manifest.Mods.Count; i++)
        {
            Mod mod = manifest.Mods[i];
            string destination = Path.Combine(modsDir, mod.File);
            string prefix = "      [" + (i + 1) + "/" + manifest.Mods.Count + "] " + mod.Id;

            if (File.Exists(destination + ".disabled"))
            {
                Console.WriteLine(prefix + " - mantido desativado manualmente");
                result.Disabled++;
                continue;
            }

            List<string> related = activeById.ContainsKey(mod.Id)
                ? activeById[mod.Id]
                : new List<string>();

            if (IsValidArtifact(mod, destination, true))
            {
                foreach (string path in related)
                {
                    if (!PathsEqual(path, destination))
                    {
                        MoveToBackup(path, backupDir);
                        result.Quarantined++;
                    }
                }
                Console.WriteLine(prefix + " - versao e hash validados");
                result.Kept++;
                continue;
            }

            int replaced = File.Exists(destination) ? 1 : 0;
            foreach (string path in related)
            {
                if (!PathsEqual(path, destination)) replaced++;
            }

            Console.Write(prefix + "... ");
            string temporary = DownloadArtifactToTemporary(mod, destination, true, attempts);
            if (temporary == null)
            {
                Console.WriteLine("ERRO - versao anterior preservada");
                result.FailedMods.Add(mod.Id + " (" + mod.File + ")");
                continue;
            }

            if (CommitArtifact(temporary, destination, related, backupDir))
            {
                Console.WriteLine("OK");
                result.Installed++;
                result.Quarantined += replaced;
            }
            else
            {
                Console.WriteLine("ERRO - nao foi possivel concluir a substituicao");
                result.FailedMods.Add(mod.Id + " (" + mod.File + ")");
            }
        }

        return result;
    }

    /// <summary>
    /// Le os IDs Fabric dos JARs ativos. Arquivos desconhecidos nao sao movidos.
    /// </summary>
    internal static Dictionary<string, List<string>> InventoryMods(string modsDir)
    {
        Dictionary<string, List<string>> result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(modsDir)) return result;

        foreach (string path in Directory.GetFiles(modsDir, "*.jar", SearchOption.TopDirectoryOnly))
        {
            string id = ReadModId(path);
            if (id == "") continue;
            if (!result.ContainsKey(id)) result[id] = new List<string>();
            result[id].Add(path);
        }
        return result;
    }

    /// <summary>
    /// Move um artefato validado para o destino e preserva tudo o que foi substituido.
    /// </summary>
    internal static bool CommitArtifact(string temporary, string destination, List<string> related, string backupDir)
    {
        List<KeyValuePair<string, string>> moved = new List<KeyValuePair<string, string>>();
        try
        {
            if (File.Exists(destination))
            {
                string backup = MoveToBackup(destination, backupDir);
                moved.Add(new KeyValuePair<string, string>(destination, backup));
            }

            foreach (string path in related)
            {
                if (PathsEqual(path, destination)) continue;
                string backup = MoveToBackup(path, backupDir);
                moved.Add(new KeyValuePair<string, string>(path, backup));
            }

            File.Move(temporary, destination);
            return true;
        }
        catch (Exception)
        {
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (!File.Exists(moved[i].Key) && File.Exists(moved[i].Value))
                    {
                        File.Move(moved[i].Value, moved[i].Key);
                    }
                }
                catch (Exception)
                {
                    // O backup continua disponivel para recuperacao manual.
                }
            }
            if (File.Exists(temporary)) File.Delete(temporary);
            return false;
        }
    }

    internal static string MoveToBackup(string path, string backupDir)
    {
        Directory.CreateDirectory(backupDir);
        string backup = Path.Combine(backupDir, Path.GetFileName(path));
        if (File.Exists(backup))
        {
            backup = Path.Combine(
                backupDir,
                Path.GetFileNameWithoutExtension(path) + "-"
                    + Guid.NewGuid().ToString("N").Substring(0, 8) + Path.GetExtension(path)
            );
        }
        File.Move(path, backup);
        return backup;
    }

    /// <summary>
    /// Baixa um arquivo temporario e so devolve quando hash, tamanho e ZIP conferem.
    /// </summary>
    internal static string DownloadArtifactToTemporary(Mod mod, string destination, bool fabricMod, int attempts)
    {
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";

        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                using (WebClient client = new WebClient())
                {
                    client.Headers.Add("User-Agent", "CaiporasInstaller/2.1");
                    client.DownloadFile(mod.Url, temporary);
                }

                if (IsValidArtifact(mod, temporary, fabricMod))
                {
                    return temporary;
                }
            }
            catch (Exception)
            {
                // A proxima tentativa cuida de falhas de rede e de conteudo.
            }

            if (File.Exists(temporary)) File.Delete(temporary);
            if (attempt < attempts)
            {
                System.Threading.Thread.Sleep(3000 * attempt);
            }
        }
        return null;
    }

    /// <summary>
    /// Confere tamanho, SHA-256, estrutura ZIP e o ID Fabric esperado.
    /// </summary>
    internal static bool IsValidArtifact(Mod mod, string path, bool fabricMod)
    {
        try
        {
            if (!File.Exists(path)) return false;
            if (mod.Size > 0 && new FileInfo(path).Length != mod.Size) return false;
            if (mod.Sha256 != "" && ComputeSha256(path) != mod.Sha256.ToLowerInvariant()) return false;

            using (ZipArchive archive = ZipFile.OpenRead(path))
            {
                bool metadataValid = !fabricMod;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (fabricMod && entry.FullName == "fabric.mod.json")
                    {
                        using (StreamReader reader = new StreamReader(entry.Open(), Encoding.UTF8))
                        {
                            metadataValid = ReadString(reader.ReadToEnd(), "id") == mod.Id;
                        }
                    }

                    using (Stream input = entry.Open())
                    {
                        input.CopyTo(Stream.Null);
                    }
                }
                return metadataValid;
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static string ComputeSha256(string path)
    {
        using (SHA256 sha = SHA256.Create())
        using (FileStream input = File.OpenRead(path))
        {
            byte[] hash = sha.ComputeHash(input);
            StringBuilder text = new StringBuilder(hash.Length * 2);
            foreach (byte value in hash) text.Append(value.ToString("x2"));
            return text.ToString();
        }
    }

    internal static string ReadModId(string path)
    {
        try
        {
            using (ZipArchive archive = ZipFile.OpenRead(path))
            {
                ZipArchiveEntry entry = archive.GetEntry("fabric.mod.json");
                if (entry == null) return "";
                using (StreamReader reader = new StreamReader(entry.Open(), Encoding.UTF8))
                {
                    return ReadString(reader.ReadToEnd(), "id");
                }
            }
        }
        catch (Exception)
        {
            return "";
        }
    }

    static bool PathsEqual(string left, string right)
    {
        return string.Equals(
            Path.GetFullPath(left),
            Path.GetFullPath(right),
            StringComparison.OrdinalIgnoreCase
        );
    }

    /// <summary>
    /// Baixa o Fabric Installer sem aceitar uma pagina de erro como executavel.
    /// </summary>
    static bool Download(string url, string destination)
    {
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            try
            {
                using (WebClient client = new WebClient())
                {
                    client.Headers.Add("User-Agent", "CaiporasInstaller/2.1");
                    client.DownloadFile(url, temporary);
                }

                if (new FileInfo(temporary).Length >= 10240)
                {
                    File.Copy(temporary, destination, true);
                    File.Delete(temporary);
                    return true;
                }
            }
            catch (Exception)
            {
                // A proxima tentativa cuida.
            }

            if (File.Exists(temporary)) File.Delete(temporary);
            if (attempt < 4) System.Threading.Thread.Sleep(3000 * attempt);
        }
        return false;
    }

    /// <summary>
    /// Le o manifesto publico. O recurso embutido cobre falha de rede ou formato invalido.
    /// </summary>
    internal static Manifest LoadManifest()
    {
        try
        {
            using (WebClient client = new WebClient())
            {
                client.Headers.Add("User-Agent", "CaiporasInstaller/2.1");
                string json = client.DownloadString(ManifestUrl);
                Manifest parsed = ParseManifest(json);
                parsed.RawJson = json;
                if (ValidateManifest(parsed))
                {
                    parsed.FromNetwork = true;
                    return parsed;
                }
            }
        }
        catch (Exception)
        {
            // O recurso embutido abaixo cobre a falta de rede.
        }

        return LoadEmbeddedManifest();
    }

    internal static Manifest LoadEmbeddedManifest()
    {
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ManifestResourceName))
        {
            if (stream == null) throw new InvalidDataException("O manifesto embutido nao foi encontrado.");
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
            {
                Manifest manifest = ParseManifest(reader.ReadToEnd());
                if (!ValidateManifest(manifest))
                {
                    throw new InvalidDataException("O manifesto embutido e invalido.");
                }
                manifest.FromNetwork = false;
                return manifest;
            }
        }
    }

    /// <summary>
    /// Le o manifesto sem uma dependencia externa de JSON. O formato e fixo e pequeno.
    /// </summary>
    internal static Manifest ParseManifest(string json)
    {
        Manifest manifest = new Manifest();

        string minecraftVersion = ReadString(json, "minecraftVersion");
        if (minecraftVersion != "") manifest.MinecraftVersion = minecraftVersion;

        string loaderVersion = ReadString(json, "fabricLoaderVersion");
        if (loaderVersion != "") manifest.FabricLoaderVersion = loaderVersion;

        string profile = ReadString(json, "profileName");
        if (profile != "") manifest.ProfileName = profile;

        long schema = ReadInt64(json, "schemaVersion");
        if (schema > 0) manifest.SchemaVersion = schema;
        manifest.Revision = ReadString(json, "revision");
        manifest.PayloadRevision = ReadString(json, "payloadRevision");

        int modsStart = json.IndexOf("\"mods\"");
        if (modsStart >= 0)
        {
            int open = json.IndexOf('[', modsStart);
            int close = open >= 0 ? json.IndexOf(']', open) : -1;
            if (open >= 0 && close > open)
            {
                string array = json.Substring(open, close - open + 1);
                int index = 0;
                while (true)
                {
                    int objectStart = array.IndexOf('{', index);
                    if (objectStart < 0) break;
                    int objectEnd = array.IndexOf('}', objectStart);
                    if (objectEnd < 0) break;

                    string block = array.Substring(objectStart, objectEnd - objectStart + 1);
                    Mod mod = ReadMod(block);
                    if (mod.Url != "") manifest.Mods.Add(mod);
                    index = objectEnd + 1;
                }
            }
        }

        int shadersStart = json.IndexOf("\"shaders\"");
        if (shadersStart >= 0)
        {
            int open = json.IndexOf('{', shadersStart);
            int close = open >= 0 ? json.IndexOf('}', open) : -1;
            if (open >= 0 && close > open)
            {
                Mod shaders = ReadMod(json.Substring(open, close - open + 1));
                if (shaders.Url != "") manifest.Shaders = shaders;
            }
        }

        return manifest;
    }

    static Mod ReadMod(string block)
    {
        Mod mod = new Mod();
        mod.Id = ReadString(block, "id");
        mod.Version = ReadString(block, "version");
        mod.File = ReadString(block, "file");
        mod.Url = ReadString(block, "url");
        mod.Size = ReadInt64(block, "size");
        mod.Sha256 = ReadString(block, "sha256").ToLowerInvariant();
        return mod;
    }

    internal static bool ValidateManifest(Manifest manifest)
    {
        if (manifest.SchemaVersion < 1 || manifest.SchemaVersion > 2) return false;
        if (manifest.Mods.Count == 0) return false;
        HashSet<string> ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Mod mod in manifest.Mods)
        {
            if (!ValidateMod(mod) || !ids.Add(mod.Id) || !files.Add(mod.File)) return false;
        }
        return manifest.Shaders == null || ValidateMod(manifest.Shaders);
    }

    static bool ValidateMod(Mod mod)
    {
        Uri url;
        return mod.Id != ""
            && mod.Version != ""
            && mod.File != ""
            && Path.GetFileName(mod.File) == mod.File
            && mod.Size > 0
            && Regex.IsMatch(mod.Sha256, "^[0-9a-f]{64}$")
            && Uri.TryCreate(mod.Url, UriKind.Absolute, out url)
            && url.Scheme == Uri.UriSchemeHttps;
    }

    internal static string ReadString(string text, string key)
    {
        Match match = Regex.Match(text, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"([^\"]*)\"");
        return match.Success ? match.Groups[1].Value : "";
    }

    static long ReadInt64(string text, string key)
    {
        Match match = Regex.Match(text, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(\\d+)");
        long value;
        return match.Success && long.TryParse(match.Groups[1].Value, out value) ? value : 0;
    }
}
