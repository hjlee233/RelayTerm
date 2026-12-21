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
