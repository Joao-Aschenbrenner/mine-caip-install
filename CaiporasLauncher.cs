using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

public partial class CaiporasInstaller
{
    internal sealed class SyncResult
    {
        public bool Success;
        public bool FromNetwork;
        public string Revision = "";
        public int Installed;
        public int Kept;
        public int Quarantined;
        public int Removed;
        public string Message = "";
    }

    static FileStream synchronizationLock;

    public static void Main(string[] args)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        string serverAddress = "";
        bool hide = false;
        foreach (string argument in args)
        {
            string value = argument.Trim();
            if (value.StartsWith("/hide") || value == "--hide") hide = true;
            else if (!value.StartsWith("/") && !value.StartsWith("--") && serverAddress == "") serverAddress = value;
        }
        if (hide) ShowWindow(GetConsoleWindow(), SW_HIDE);

        string mcDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");
        string dataDir = Path.Combine(mcDir, "caiporas");
        try
        {
            Directory.CreateDirectory(dataDir);
            synchronizationLock = AcquireSynchronizationLock(dataDir);
            serverAddress = ResolveServerAddress(serverAddress, dataDir);
            RunLauncherMenu(mcDir, dataDir, serverAddress);
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            Console.WriteLine("Nao foi possivel iniciar o Caiporas Installer: " + ex.Message);
            Console.WriteLine("Se outra janela do instalador estiver aberta, feche-a e tente novamente.");
            Console.WriteLine("Pressione ENTER para sair...");
            Console.ReadLine();
        }
        finally
        {
            if (synchronizationLock != null) synchronizationLock.Dispose();
        }
    }

    internal static FileStream AcquireSynchronizationLock(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        string path = Path.Combine(dataDir, "synchronize.lock");
        FileStream stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (stream.Length == 0) stream.WriteByte(0);
        return stream;
    }

    static string ResolveServerAddress(string supplied, string dataDir)
    {
        string path = Path.Combine(dataDir, "server-address.txt");
        string address = (supplied ?? "").Trim();
        if (address == "" && File.Exists(path)) address = File.ReadAllText(path).Trim();
        if (address == "")
        {
            Console.Write("Digite o endereco do servidor: ");
            address = (Console.ReadLine() ?? "").Trim();
        }
        if (address.Length > 255) throw new InvalidDataException("O endereco do servidor e invalido.");
        if (address != "") WriteTextAtomic(path, address + Environment.NewLine);
        return address;
    }

    static void RunLauncherMenu(string mcDir, string dataDir, string serverAddress)
    {
        string modsDir = Path.Combine(mcDir, "mods");
        Directory.CreateDirectory(modsDir);
        SyncResult result = Synchronize(mcDir, dataDir, modsDir);

        while (true)
        {
            Console.WriteLine();
            Console.WriteLine("=== Minecraft Caiporas ===");
            if (serverAddress != "") Console.WriteLine("Servidor: " + serverAddress);
            Console.WriteLine(result.Success
                ? "Pacote validado" + (result.FromNetwork ? " e sincronizado." : " (modo offline).")
                : "O pacote ainda nao esta completo. Revise os erros acima.");
            Console.WriteLine();
            Console.WriteLine("[1] Jogar");
            Console.WriteLine("[2] Verificar/atualizar");
            Console.WriteLine("[3] Shaders (opcional)");
            Console.WriteLine("[0] Sair");
            Console.Write("Escolha: ");
            ConsoleKey key = Console.ReadKey(true).Key;
            Console.WriteLine();

            if (key == ConsoleKey.D1 || key == ConsoleKey.NumPad1)
            {
                if (!result.Success || !IsPackComplete(LoadManifestWithCache(dataDir), modsDir))
                {
                    Console.WriteLine("Atualize e corrija o pacote antes de abrir o Launcher.");
                    continue;
                }
                OpenMinecraftLauncher();
                return;
            }
            if (key == ConsoleKey.D2 || key == ConsoleKey.NumPad2)
            {
                result = Synchronize(mcDir, dataDir, modsDir);
                continue;
            }
            if (key == ConsoleKey.D3 || key == ConsoleKey.NumPad3)
            {
                OfferOptionalShader(mcDir, dataDir);
                continue;
            }
            if (key == ConsoleKey.D0 || key == ConsoleKey.NumPad0 || key == ConsoleKey.Escape) return;
        }
    }

    internal static SyncResult Synchronize(string mcDir, string dataDir, string modsDir)
    {
        SyncResult result = new SyncResult();
        Console.WriteLine();
        Console.WriteLine("[1/2] Consultando o manifesto publico...");
        Manifest manifest = LoadManifestWithCache(dataDir);
        result.FromNetwork = manifest.FromNetwork;
        result.Revision = manifest.Revision;
        Console.WriteLine(manifest.FromNetwork
            ? "Manifesto online validado" + (manifest.Revision == "" ? "." : ": " + manifest.Revision)
            : "Sem acesso ao manifesto online. Usando a ultima copia local valida.");

        if (!HasFabricProfile(mcDir, manifest.MinecraftVersion, manifest.FabricLoaderVersion))
        {
            Console.WriteLine("Fabric Loader " + manifest.FabricLoaderVersion + " nao encontrado.");
            Console.Write("Instalar agora? (S/N): ");
            ConsoleKeyInfo key = Console.ReadKey();
            Console.WriteLine();
            if (key.Key == ConsoleKey.S || key.Key == ConsoleKey.Enter)
                InstallFabric(manifest.MinecraftVersion, manifest.FabricLoaderVersion);
        }

        string backupDir = Path.Combine(mcDir, "caiporas-backup", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Console.WriteLine("[2/2] Sincronizando mods...");
        ModInstallSummary install = InstallMods(manifest, modsDir, backupDir);
        result.Installed = install.Installed;
        result.Kept = install.Kept;
        result.Quarantined = install.Quarantined;
        result.Removed = RemoveStaleManagedMods(manifest, modsDir, dataDir, backupDir, install.FailedMods.Count == 0);
        result.Success = install.FailedMods.Count == 0
            && HasFabricProfile(mcDir, manifest.MinecraftVersion, manifest.FabricLoaderVersion)
            && IsPackComplete(manifest, modsDir);

        if (result.Success)
        {
            SaveInstalledState(manifest, dataDir);
            if (manifest.FromNetwork) WriteTextAtomic(Path.Combine(dataDir, "client-mods.cached.json"), manifest.RawJson);
            Console.WriteLine("Sincronizacao concluida: " + install.Installed + " baixados, "
                + install.Kept + " ja validados, " + result.Removed + " removidos do pacote antigo.");
        }
        else
        {
            result.Message = "Pacote incompleto; o recibo e o cache da ultima sincronizacao foram preservados.";
            Console.WriteLine(result.Message);
            foreach (string failed in install.FailedMods) Console.WriteLine("  - " + failed);
        }
        return result;
    }

    internal static Manifest LoadManifestWithCache(string dataDir)
    {
        Manifest manifest = LoadManifest();
        if (manifest.FromNetwork) return manifest;
        return LoadCachedManifest(dataDir) ?? manifest;
    }

    internal static Manifest LoadCachedManifest(string dataDir)
    {
        string cachePath = Path.Combine(dataDir, "client-mods.cached.json");
        if (!File.Exists(cachePath)) return null;
        try
        {
            string json = File.ReadAllText(cachePath, Encoding.UTF8);
            Manifest cached = ParseManifest(json);
            cached.RawJson = json;
            return ValidateManifest(cached) ? cached : null;
        }
        catch (Exception)
        {
            Console.WriteLine("O cache local era invalido; o fallback embutido sera usado.");
            return null;
        }
    }

    internal static bool IsPackComplete(Manifest manifest, string modsDir)
    {
        if (!ValidateManifest(manifest)) return false;
        foreach (Mod mod in manifest.Mods)
        {
            string destination = Path.Combine(modsDir, mod.File);
            if (IsValidArtifact(mod, destination, true)) continue;
            if (File.Exists(destination + ".disabled") && IsValidArtifact(mod, destination + ".disabled", true)) continue;
            return false;
        }
        return true;
    }

    internal static int RemoveStaleManagedMods(Manifest manifest, string modsDir, string dataDir,
        string backupDir, bool synchronized)
    {
        if (!synchronized) return 0;
        HashSet<string> expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Mod mod in manifest.Mods) expected.Add(mod.File);
        string statePath = Path.Combine(dataDir, "installed-state.json");
        if (!File.Exists(statePath)) return 0;

        int removed = 0;
        foreach (string file in ReadInstalledFiles(statePath))
        {
            if (expected.Contains(file)) continue;
            string path = Path.Combine(modsDir, file);
            if (!File.Exists(path)) continue;
            MoveToBackup(path, backupDir);
            removed++;
        }
        return removed;
    }

    internal static List<string> ReadInstalledFiles(string statePath)
    {
        List<string> files = new List<string>();
        string json = File.ReadAllText(statePath, Encoding.UTF8);
        int start = json.IndexOf("\"managedFiles\"", StringComparison.Ordinal);
        if (start < 0) return files;
        int open = json.IndexOf('[', start);
        int close = open >= 0 ? json.IndexOf(']', open) : -1;
        if (open < 0 || close <= open) return files;
        foreach (Match match in Regex.Matches(json.Substring(open, close - open + 1), "\"([^\"]+)\""))
        {
            string file = match.Groups[1].Value;
            if (Path.GetFileName(file) == file && file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) files.Add(file);
        }
        return files;
    }

    internal static void SaveInstalledState(Manifest manifest, string dataDir)
    {
        StringBuilder json = new StringBuilder();
        json.Append("{\"schemaVersion\":").Append(manifest.SchemaVersion);
        json.Append(",\"revision\":\"").Append(JsonEscape(manifest.Revision)).Append("\"");
        json.Append(",\"payloadRevision\":\"").Append(JsonEscape(manifest.PayloadRevision)).Append("\"");
        json.Append(",\"managedFiles\":[");
        for (int i = 0; i < manifest.Mods.Count; i++)
        {
            if (i > 0) json.Append(',');
            json.Append('\"').Append(JsonEscape(manifest.Mods[i].File)).Append('\"');
        }
        json.Append("]}\n");
        WriteTextAtomic(Path.Combine(dataDir, "installed-state.json"), json.ToString());
    }

    static string JsonEscape(string value)
    {
        return (value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"")
            .Replace("\r", "\\r").Replace("\n", "\\n");
    }

    internal static void WriteTextAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    static void OfferOptionalShader(string mcDir, string dataDir)
    {
        Manifest manifest = LoadManifestWithCache(dataDir);
        if (manifest.Shaders == null)
        {
            Console.WriteLine("Nenhum shader opcional foi publicado.");
            return;
        }
        string shadersDir = Path.Combine(mcDir, "shaderpacks");
        Directory.CreateDirectory(shadersDir);
        string destination = Path.Combine(shadersDir, manifest.Shaders.File);
        if (IsValidArtifact(manifest.Shaders, destination, false))
        {
            Console.WriteLine("O shader opcional ja esta instalado e validado.");
            return;
        }
        Console.Write("Baixar " + manifest.Shaders.File + "? (S/N): ");
        ConsoleKeyInfo key = Console.ReadKey();
        Console.WriteLine();
        if (key.Key != ConsoleKey.S) return;
        string backupDir = Path.Combine(mcDir, "caiporas-backup", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        string temporary = DownloadArtifactToTemporary(manifest.Shaders, destination, false, 4);
        if (temporary != null && CommitArtifact(temporary, destination, new List<string>(), backupDir))
            Console.WriteLine("Shader instalado. Ative-o nas opcoes de video do Minecraft.");
        else Console.WriteLine("Nao foi possivel instalar o shader; o arquivo anterior foi preservado.");
    }

    static void OpenMinecraftLauncher()
    {
        Console.WriteLine("Abrindo o Minecraft Launcher oficial...");
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = "shell:AppsFolder\\Microsoft.4297127D64EC6_8wekyb3d8bbwe!Minecraft",
            UseShellExecute = true
        });
        Console.WriteLine("Se o Launcher nao iniciar o jogo sozinho, selecione o perfil Fabric e clique em Jogar.");
    }
}
