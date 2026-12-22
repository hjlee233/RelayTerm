using System.Text;
using System.Text.Json;
using RelayTerm;

internal static partial class Program
{
    private static void AuthRouting()
    {
        Check(Arguments(Saved with { Auth=AuthMode.PublicKey }).Contains("PreferredAuthentications=publickey"), "Public key option missing.");
        var interactive = Arguments(Saved with { Auth=AuthMode.Interactive, Identity=@"C:\missing.pem" });
        Check(interactive.Contains("PreferredAuthentications=keyboard-interactive") && !interactive.Contains("-i"), "Wrong interactive mode.");
        ExpectStoreError(() => (Saved with { Auth=AuthMode.Password }).CommandLine());
    }

    private static void V2Settings()
    {
        foreach (var portable in new[] {false,true})
        {
            using var install = new Fixture();
            var root = Directory.CreateDirectory(Path.Combine(install.Root,"Config")).FullName;
            string key=Path.Combine(install.Root,"한글 key.pem");
            File.WriteAllText(key,"fixture only");
            var old = new {Version=1, Folders=Array.Empty<string>(), Sessions=new[]{
                new {Name="old", Folder="", Host="example.invalid", Port=22, User="demo", Key=portable ? Path.GetFileName(key) : key},
                new {Name="plain", Folder="", Host="example.invalid", Port=22, User="demo", Key=(string)null!}
            }};
            var store=new SessionStore(root,portable);
            string before=JsonSerializer.Serialize(old);
            File.WriteAllText(store.FilePath,before);
            store.Load();
            var p = store.Profiles[0];
            Check(File.ReadAllText(store.FilePath)==before && p.Identity==key && p.Auth==AuthMode.Auto &&
                Arguments(p).Contains(key) && store.Profiles[1].Auth==AuthMode.Ask, "Old PEM path or auth lost.");
            Check(store.Profiles.All(profile => profile.Sftp == new SftpSettings()),
                "Existing settings without SFTP fields should use the defaults.");
            store.SaveSession(p,p with { Auth=AuthMode.Password });
            store.Load();
            Check(store.Profiles[0].Identity==key,"Switching to password lost key.");
            foreach (var mode in new[] {ImportMode.Update,ImportMode.Replace})
            {
                store.Import(new Catalog([p with { Identity=null }],[]),mode);
                store.Load();
                Check(store.Profiles.Single(x=>x.Name=="old").Identity==key,"Import lost key.");
            }
        }
    }

    private static void PasswordLifecycle()
    {
        using var dir=new Fixture();
        var vault=Path.Combine(dir.Root,"vault");
        var store=new SessionStore(Path.Combine(dir.Root,"Config"),true,vault);
        store.Load(dir.Root);
        store.SaveFolder(null,"",Saved.Folder);
        var secret=Encoding.UTF8.GetBytes("synthetic / 비밀번호 123!");
        var p=store.SaveWithPassword(null,Saved,secret);
        store.Load();
        var saved=store.Profiles.Single();
        Check(saved.Auth==AuthMode.Password && saved.CredentialId!=null && PasswordVault.Read(saved,vault)!.SequenceEqual(secret),"Saved credential not usable.");
        Check(!File.ReadAllText(store.FilePath).Contains("synthetic") &&
            File.ReadAllText(store.FilePath).IndexOf(Convert.ToBase64String(secret),StringComparison.Ordinal)<0 &&
            !Encoding.UTF8.GetString(File.ReadAllBytes(Directory.GetFiles(vault).Single())).Contains("synthetic"),"Credential exposed.");
        Check(PasswordVault.Read(p with {Host="other.invalid"},vault)==null && PasswordVault.Read(p with {User="other"},vault)==null &&
              PasswordVault.Read(p with {Port=2022},vault)==null,"Credential reused for wrong server.");
        store.SaveFolder(Saved.Folder,"","renamed");
        var moved=store.Profiles.Single();
        Check(PasswordVault.Exists(moved,vault),"Moved credential lost.");
        var updated=store.SaveWithPassword(moved,moved,"new password"u8.ToArray());
        Check(!PasswordVault.Exists(p,vault) && PasswordVault.Exists(updated,vault),"Old password not removed.");
        store.SaveSession(updated,updated with { Host="changed.invalid" });
        Check(!PasswordVault.Exists(updated,vault) && store.Profiles.Single().CredentialId==null,"Endpoint binding not cleared.");
        var last=store.SaveWithPassword(store.Profiles.Single(),store.Profiles.Single(),secret);
        store.DeleteFolder("renamed");
        Check(!PasswordVault.Exists(last,vault),"Password persisted after deletion.");
    }

    private static void PortableCredentialIsolation()
    {
        using var dir = new Fixture();
        var vault = ArchiveVault(dir);
        var source = ArchiveStoreFor(dir);
        var key = Path.Combine(dir.Root, "reference.pem");
        File.WriteAllText(key, "test only");
        var saved = source.SaveWithPassword(null, Saved with { Folder = "", Identity = key },
            "copy-only"u8.ToArray());
        string initial = File.ReadAllText(source.FilePath);
        SessionStore Copy(string folder, string json, string? otherVault = null)
        {
            var path = Directory.CreateDirectory(Path.Combine(dir.Root, folder, "Config")).FullName;
            var result = new SessionStore(path, true, otherVault ?? vault);
            File.WriteAllText(result.FilePath, json);
            result.Load();
            return result;
        }
        void CheckPassword(Profile p)
        {
            var secret = PasswordVault.Read(p, vault);
            try { Check(secret != null && secret.AsSpan().SequenceEqual("copy-only"u8), "Isolated login unusable."); }
            finally { if (secret != null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret); }
        }
        var copy = Copy("second", initial);
        var cloned = copy.Profiles.Single();
        var isolated = File.ReadAllText(copy.FilePath);
        Check(cloned.CredentialId != saved.CredentialId && cloned.Identity == Path.Combine(dir.Root, "second", "reference.pem")
            && !isolated.Contains("copy-only") && !isolated.Contains("second") &&
            File.ReadAllText(source.FilePath) == initial, "Portable copy changed source, exposed data or reused credential ID.");
        CheckPassword(cloned);
        copy.Load();
        Check(copy.Profiles.Single() == cloned && File.ReadAllText(copy.FilePath) == isolated &&
            Directory.GetFiles(vault).Length == 2, "Reopening the copy duplicated its credential.");
        var replacement = copy.SaveWithPassword(cloned, cloned, "new"u8.ToArray());
        copy.DeleteSession(replacement);
        Check(Directory.GetFiles(vault).Length == 1, "Retired copy credentials left behind.");
        CheckPassword(saved);

        var legacy = System.Text.Json.Nodes.JsonNode.Parse(initial)!;
        legacy["Sessions"]![0]!.AsObject().Remove("CredentialOwner");
        var migrated = Copy("old", legacy.ToJsonString());
        var migratedLogin = migrated.Profiles.Single();
        Check(migratedLogin.CredentialId != saved.CredentialId, "Older portable copy did not isolate its password.");
        CheckPassword(migratedLogin);
        var missing = Copy("other-pc", initial, Path.Combine(dir.Root, "empty-vault"));
        Check(missing.Profiles.Single().CredentialId == saved.CredentialId && File.ReadAllText(missing.FilePath) == initial &&
            missing.Warnings.Count == 1, "A missing credential was discarded or silently claimed.");
        source.DeleteSession(saved);
        CheckPassword(migratedLogin);
        migrated.DeleteSession(migratedLogin);
        Check(Directory.GetFiles(vault).Length == 0, "Deleting isolated profiles did not retire their credentials.");
    }

    private static void ExternalImportImpact()
    {
        var prior = Saved with { Folder = "", Auth = AuthMode.Password, CredentialId = Guid.NewGuid(),
            Sftp = new SftpSettings("~/work"), Identity = @"C:\fake.pem" };
        var same = Saved with { Folder = "" };
        var other = prior with { Name = "unmatched", CredentialId = Guid.NewGuid() };
        var current = new[] { prior, other };
        foreach (var profile in new[] { same with { Host = "new.invalid" }, same with { Port = 2222 },
            same with { User = "changed" } })
        {
            var incoming = new Catalog([profile], []);
            Check(RelayTerm.ExternalImportImpact.Compare(current, incoming, ImportMode.Add) == new RelayTerm.ExternalImportImpact(0,0,0,0) &&
                  RelayTerm.ExternalImportImpact.Compare(current, incoming, ImportMode.Update) == new RelayTerm.ExternalImportImpact(1,1,1,1) &&
                  RelayTerm.ExternalImportImpact.Compare(current, incoming, ImportMode.Replace) == new RelayTerm.ExternalImportImpact(1,2,2,2),
                  "External merge preview failed to distinguish a changed target from an unmatched session.");
        }
        Check(RelayTerm.ExternalImportImpact.Compare(current, new Catalog([same], []), ImportMode.Update) ==
              new RelayTerm.ExternalImportImpact(0,0,0,0), "Same-target update should keep credentials and SFTP.");
        Check(RelayTerm.ExternalImportImpact.Compare(current, new Catalog([same], []), ImportMode.Replace) ==
              new RelayTerm.ExternalImportImpact(0,2,1,2), "Replacement preserves the same target's key only.");
        ExpectStoreError(() => RelayTerm.ExternalImportImpact.Compare(current, new Catalog([same,same], []), ImportMode.Update));
    }

    private static void CheckServerKey()
    {
        using var dir=new Fixture();
        var pin="SHA256:"+new string('A',43);
        Check(!HostTrust.Verify(Saved,"key",pin,_=>false,dir.Root),"Untrusted accepted.");
        Check(HostTrust.Verify(Saved,"key",pin,_=>true,dir.Root),"Trust failed.");
        Check(HostTrust.Verify(Saved,"key",pin,_=>false,dir.Root),"Known host prompted again.");
        ExpectStoreError(()=>HostTrust.Verify(Saved,"key",pin+"x",_=>true,dir.Root));
        Check(!HostTrust.Verify(Saved with {Port=1234},"key",pin,_=>false,dir.Root),"Port isolation failed.");
    }
}
