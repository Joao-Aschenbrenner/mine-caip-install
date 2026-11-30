using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

public class CaiporasInstallerTests
{
    static int passed;
    static int failed;

    public static void Main(string[] args)
    {
        if (args.Length < 1) throw new ArgumentException("Informe o caminho de client-mods.json.");

        Run("versao atual, duplicados, desconhecido e disabled", TestCurrentAndDuplicates);
        Run("substituicao de JAR corrompido", TestCorruptExpectedIsReplaced);
        Run("falha de download preserva versao valida", TestFailedDownloadPreservesOldVersion);
        Run("ID Fabric incorreto e rejeitado", TestWrongMetadataIsRejected);
        Run("manifesto exige hash e nome seguro", TestManifestValidation);
        Run("fallback embutido equivale ao manifesto", () => TestEmbeddedManifest(args[0]));
        Run("cache offline preserva revisao e rejeita schema novo", () => TestCacheAndSchema(args[0]));
        Run("pacote completo por hash e disabled", TestPackCompleteness);
        Run("mods removidos do manifest vao para backup", TestStaleManagedRemoval);
        Run("recibo transacional lista arquivos administrados", TestInstalledState);
        Run("lock impede sincronizacoes simultaneas", TestSynchronizationLock);
        if (args.Length > 1) Run("artefatos do stage correspondem ao manifesto", () => TestStageArtifacts(args[0], args[1]));

        Console.WriteLine();
        Console.WriteLine("RESULTADO: " + passed + " passaram, " + failed + " falharam.");
        if (failed > 0) Environment.Exit(1);
    }

    static void Run(string name, Action test)
    {
        try
        {
            test();
            passed++;
            Console.WriteLine("[PASS] " + name);
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("[FAIL] " + name + ": " + ex.Message);
        }
    }

    static void TestCurrentAndDuplicates()
    {
        string root = NewTempDirectory();
        try
        {
            string mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string backup = Path.Combine(root, "backup");

            string expectedPath = CreateJar(source, "sodium", "0.6.13", "expected.jar");
            CaiporasInstaller.Mod expected = Describe("sodium", "0.6.13", "sodium-current.jar", expectedPath);
            File.Copy(expectedPath, Path.Combine(mods, expected.File));
            CreateJar(mods, "sodium", "0.5.0", "sodium-old.jar");
            CreateJar(mods, "sodium", "0.6.13", "sodium-copy.jar");
            CreateJar(mods, "unknown-mod", "9.0", "unknown.jar");

            string disabledPath = CreateJar(source, "iris", "1.8.8", "iris-source.jar");
            CaiporasInstaller.Mod iris = Describe("iris", "1.8.8", "iris-current.jar", disabledPath);
            File.Copy(disabledPath, Path.Combine(mods, iris.File + ".disabled"));

            CaiporasInstaller.ModInstallSummary result = CaiporasInstaller.InstallMods(
                Manifest(expected, iris), mods, backup, 1
            );

            Assert(result.Kept == 1, "O JAR atual nao foi mantido.");
            Assert(result.Disabled == 1, "O .disabled nao foi reconhecido.");
            Assert(result.Quarantined == 2, "Os dois JARs antigos nao foram contabilizados.");
            Assert(result.FailedMods.Count == 0, "Houve falha inesperada.");
            Assert(!File.Exists(Path.Combine(mods, "sodium-old.jar")), "A versao antiga continua ativa.");
            Assert(!File.Exists(Path.Combine(mods, "sodium-copy.jar")), "A copia continua ativa.");
            Assert(File.Exists(Path.Combine(backup, "sodium-old.jar")), "A versao antiga nao foi para backup.");
            Assert(File.Exists(Path.Combine(backup, "sodium-copy.jar")), "A copia nao foi para backup.");
            Assert(File.Exists(Path.Combine(mods, "unknown.jar")), "Um mod desconhecido foi alterado.");
            Assert(File.Exists(Path.Combine(mods, iris.File + ".disabled")), "O .disabled foi alterado.");
            Assert(!File.Exists(Path.Combine(mods, iris.File)), "O Iris foi reativado indevidamente.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static void TestCorruptExpectedIsReplaced()
    {
        string root = NewTempDirectory();
        try
        {
            string mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string backup = Path.Combine(root, "backup");
            string official = CreateJar(source, "sodium", "0.6.13", "official.jar");
            CaiporasInstaller.Mod mod = Describe("sodium", "0.6.13", "sodium-current.jar", official);
            string destination = Path.Combine(mods, mod.File);
            File.WriteAllText(destination, "arquivo incompleto");
            CreateJar(mods, "unknown-mod", "9.0", "unknown.jar");

            CaiporasInstaller.ModInstallSummary result = CaiporasInstaller.InstallMods(
                Manifest(mod), mods, backup, 1
            );

            Assert(result.Installed == 1, "A substituicao nao foi instalada.");
            Assert(result.Quarantined == 1, "O arquivo corrompido nao foi para backup.");
            Assert(CaiporasInstaller.ComputeSha256(destination) == mod.Sha256, "O hash final difere do oficial.");
            Assert(File.ReadAllText(Path.Combine(backup, mod.File)) == "arquivo incompleto", "O backup mudou de conteudo.");
            Assert(File.Exists(Path.Combine(mods, "unknown.jar")), "Um mod desconhecido foi alterado.");
            Assert(Directory.GetFiles(mods, "*.part").Length == 0, "Restou um download temporario.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static void TestFailedDownloadPreservesOldVersion()
    {
        string root = NewTempDirectory();
        try
        {
            string mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string backup = Path.Combine(root, "backup");
            string official = CreateJar(source, "sodium", "0.6.13", "official.jar");
            CaiporasInstaller.Mod mod = Describe("sodium", "0.6.13", "sodium-current.jar", official);
            mod.Url = new Uri(Path.Combine(source, "missing.jar")).AbsoluteUri;
            string oldPath = CreateJar(mods, "sodium", "0.5.0", "sodium-old.jar");
            string oldHash = CaiporasInstaller.ComputeSha256(oldPath);

            CaiporasInstaller.ModInstallSummary result = CaiporasInstaller.InstallMods(
                Manifest(mod), mods, backup, 1
            );

            Assert(result.FailedMods.Count == 1, "A falha esperada nao foi reportada.");
            Assert(File.Exists(oldPath), "A versao antiga valida foi removida.");
            Assert(CaiporasInstaller.ComputeSha256(oldPath) == oldHash, "A versao antiga mudou.");
            Assert(!File.Exists(Path.Combine(mods, mod.File)), "Um destino invalido foi criado.");
            Assert(!Directory.Exists(backup), "Um backup foi criado sem substituicao.");
            Assert(Directory.GetFiles(mods, "*.part").Length == 0, "Restou um download parcial.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static void TestWrongMetadataIsRejected()
    {
        string root = NewTempDirectory();
        try
        {
            string path = CreateJar(root, "other-id", "1.0", "wrong.jar");
            CaiporasInstaller.Mod mod = Describe("sodium", "1.0", "sodium.jar", path);
            Assert(!CaiporasInstaller.IsValidArtifact(mod, path, true), "O ID errado foi aceito.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static void TestManifestValidation()
    {
        string root = NewTempDirectory();
        try
        {
            string path = CreateJar(root, "sodium", "1.0", "sodium.jar");
            CaiporasInstaller.Mod mod = Describe("sodium", "1.0", "sodium.jar", path);
            mod.Url = "https://example.invalid/sodium.jar";
            mod.Sha256 = "";
            Assert(!CaiporasInstaller.ValidateManifest(Manifest(mod)), "Manifesto sem hash foi aceito.");
            mod.Sha256 = CaiporasInstaller.ComputeSha256(path);
            mod.File = "..\\sodium.jar";
            Assert(!CaiporasInstaller.ValidateManifest(Manifest(mod)), "Path traversal foi aceito.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static void TestEmbeddedManifest(string manifestPath)
    {
        CaiporasInstaller.Manifest disk = CaiporasInstaller.ParseManifest(File.ReadAllText(manifestPath));
        CaiporasInstaller.Manifest embedded = CaiporasInstaller.LoadEmbeddedManifest();
        Assert(CaiporasInstaller.ValidateManifest(disk), "O manifesto do repositorio e invalido.");
        Assert(CaiporasInstaller.ValidateManifest(embedded), "O manifesto embutido e invalido.");
        Assert(disk.Mods.Count == embedded.Mods.Count, "A quantidade de mods difere.");
        for (int i = 0; i < disk.Mods.Count; i++)
        {
            CaiporasInstaller.Mod left = disk.Mods[i];
            CaiporasInstaller.Mod right = embedded.Mods[i];
            Assert(left.Id == right.Id && left.Version == right.Version && left.File == right.File
                && left.Url == right.Url && left.Size == right.Size && left.Sha256 == right.Sha256,
                "O mod embutido difere na posicao " + i + ".");
        }
        Assert(disk.Shaders.Sha256 == embedded.Shaders.Sha256 && disk.Shaders.Size == embedded.Shaders.Size,
            "O shader embutido difere.");
    }

    static void TestStageArtifacts(string manifestPath, string stageDirectory)
    {
        CaiporasInstaller.Manifest manifest = CaiporasInstaller.ParseManifest(File.ReadAllText(manifestPath));
        Assert(CaiporasInstaller.ValidateManifest(manifest), "O manifesto publicado e invalido.");
        foreach (CaiporasInstaller.Mod mod in manifest.Mods)
        {
            string path = Path.Combine(stageDirectory, mod.File);
            Assert(File.Exists(path), "Artefato ausente: " + mod.File);
            Assert(new FileInfo(path).Length == mod.Size, "Tamanho divergente: " + mod.File);
            Assert(CaiporasInstaller.ComputeSha256(path) == mod.Sha256, "SHA divergente: " + mod.File);
            Assert(CaiporasInstaller.IsValidArtifact(mod, path, true), "Artefato rejeitado: " + mod.File);
        }
    }

    static void TestCacheAndSchema(string manifestPath)
    {
        string root = NewTempDirectory();
        try
        {
            string data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
            string json = File.ReadAllText(manifestPath);
            json = json.Insert(json.IndexOf('{') + 1,
                "\"schemaVersion\":2,\"revision\":\"rev-test\",\"payloadRevision\":\"payload-test\",");
            CaiporasInstaller.WriteTextAtomic(Path.Combine(data, "client-mods.cached.json"), json);
            CaiporasInstaller.Manifest cached = CaiporasInstaller.LoadCachedManifest(data);
            Assert(cached != null, "O cache valido nao foi carregado.");
            Assert(cached.Revision == "rev-test" && cached.PayloadRevision == "payload-test",
                "A revisao do cache nao foi preservada.");
            Assert(cached.SchemaVersion == 2, "O schema do cache nao foi lido.");
            CaiporasInstaller.WriteTextAtomic(Path.Combine(data, "client-mods.cached.json"),
                json.Replace("\"schemaVersion\":2", "\"schemaVersion\":99"));
            Assert(CaiporasInstaller.LoadCachedManifest(data) == null, "Um schema incompativel foi aceito.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static void TestPackCompleteness()
    {
        string root = NewTempDirectory();
        try
        {
            string mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string jar = CreateJar(source, "sodium", "1.0", "sodium.jar");
            CaiporasInstaller.Mod mod = Describe("sodium", "1.0", "sodium-current.jar", jar);
            mod.Url = "https://example.invalid/sodium-current.jar";
            CaiporasInstaller.Manifest manifest = Manifest(mod);
            Assert(!CaiporasInstaller.IsPackComplete(manifest, mods), "Um pacote sem arquivos foi aceito.");
            File.Copy(jar, Path.Combine(mods, mod.File));
            Assert(CaiporasInstaller.IsPackComplete(manifest, mods), "Um pacote valido foi rejeitado.");
            File.Move(Path.Combine(mods, mod.File), Path.Combine(mods, mod.File + ".disabled"));
            Assert(CaiporasInstaller.IsPackComplete(manifest, mods), "Um mod manualmente desativado nao foi respeitado.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static void TestStaleManagedRemoval()
    {
        string root = NewTempDirectory();
        try
        {
            string mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
            string data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string backup = Path.Combine(root, "backup");
            string jar = CreateJar(source, "sodium", "1.0", "sodium.jar");
            CaiporasInstaller.Mod mod = Describe("sodium", "1.0", "current.jar", jar);
            File.Copy(jar, Path.Combine(mods, mod.File));
            CreateJar(mods, "old-managed", "1.0", "old.jar");
            CreateJar(mods, "personal", "1.0", "personal.jar");
            File.WriteAllText(Path.Combine(data, "installed-state.json"),
                "{\"managedFiles\":[\"current.jar\",\"old.jar\"]}");
            int removed = CaiporasInstaller.RemoveStaleManagedMods(Manifest(mod), mods, data, backup, true);
            Assert(removed == 1, "O mod antigo nao foi removido exatamente uma vez.");
            Assert(!File.Exists(Path.Combine(mods, "old.jar")), "O mod antigo continua ativo.");
            Assert(File.Exists(Path.Combine(backup, "old.jar")), "O mod antigo nao foi para backup.");
            Assert(File.Exists(Path.Combine(mods, "personal.jar")), "Um mod pessoal foi removido.");
            Assert(File.Exists(Path.Combine(mods, "current.jar")), "O mod atual foi removido.");
            Assert(CaiporasInstaller.RemoveStaleManagedMods(Manifest(), mods, data, backup, false) == 0,
                "Uma sincronizacao falhada removeu arquivos.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static void TestInstalledState()
    {
        string root = NewTempDirectory();
        try
        {
            string data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
            CaiporasInstaller.Manifest manifest = Manifest(
                new CaiporasInstaller.Mod { Id = "one", File = "one.jar" },
                new CaiporasInstaller.Mod { Id = "two", File = "two.jar" });
            manifest.Revision = "rev-1";
            manifest.PayloadRevision = "payload-1";
            string path = Path.Combine(data, "installed-state.json");
            CaiporasInstaller.SaveInstalledState(manifest, data);
            CaiporasInstaller.SaveInstalledState(manifest, data);
            var files = CaiporasInstaller.ReadInstalledFiles(path);
            Assert(files.Count == 2 && files[0] == "one.jar" && files[1] == "two.jar",
                "O recibo nao preservou os arquivos administrados.");
            string json = File.ReadAllText(path);
            Assert(json.Contains("rev-1") && json.Contains("payload-1"), "O recibo perdeu a revisao.");
            Assert(Directory.GetFiles(data, "*.tmp").Length == 0, "Restou arquivo temporario do recibo.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static void TestSynchronizationLock()
    {
        string root = NewTempDirectory();
        FileStream first = null;
        FileStream second = null;
        try
        {
            first = CaiporasInstaller.AcquireSynchronizationLock(root);
            bool blocked = false;
            try
            {
                second = CaiporasInstaller.AcquireSynchronizationLock(root);
            }
            catch (IOException)
            {
                blocked = true;
            }
            Assert(blocked, "Uma segunda sincronizacao foi permitida.");
        }
        finally
        {
            if (second != null) second.Dispose();
            if (first != null) first.Dispose();
            second = CaiporasInstaller.AcquireSynchronizationLock(root);
            second.Dispose();
            Directory.Delete(root, true);
        }
    }

    static CaiporasInstaller.Manifest Manifest(params CaiporasInstaller.Mod[] mods)
    {
        CaiporasInstaller.Manifest manifest = new CaiporasInstaller.Manifest();
        manifest.Mods = new List<CaiporasInstaller.Mod>(mods);
        return manifest;
    }

    static CaiporasInstaller.Mod Describe(string id, string version, string file, string source)
    {
        CaiporasInstaller.Mod mod = new CaiporasInstaller.Mod();
        mod.Id = id;
        mod.Version = version;
        mod.File = file;
        mod.Url = new Uri(source).AbsoluteUri;
        mod.Size = new FileInfo(source).Length;
        mod.Sha256 = CaiporasInstaller.ComputeSha256(source);
        return mod;
    }

    static string CreateJar(string directory, string id, string version, string file)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, file);
        using (ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            WriteEntry(archive, "fabric.mod.json", "{\"id\":\"" + id + "\",\"version\":\"" + version + "\"}");
            WriteEntry(archive, "assets/test/data.txt", Guid.NewGuid().ToString("N"));
        }
        return path;
    }

    static void WriteEntry(ZipArchive archive, string name, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name);
        using (StreamWriter writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
        {
            writer.Write(content);
        }
    }

    static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "caiporas-installer-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
