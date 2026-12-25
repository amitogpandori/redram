using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace SmartRAM;
public sealed record BackupFile(string Path,long Length,string Sha256);
public sealed record BackupManifest(int Version,DateTime CreatedUtc,List<BackupFile> Files,List<string> Directories);
public sealed record BackupReport(int Files,long Bytes,string Path);
/// <summary>File-only archive. No raw writes, no overwrite, no NTFS ACL/ADS/system-state claims.</summary>
public static class FileBackupArchive
{
    const string ManifestName="manifest.json";
    static StringComparison Comparison=>OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
    static StringComparer Comparer=>OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal;
    internal static string SafePath(string path)
    {
        var full=Path.GetFullPath(path);
        for(string? cursor=full;cursor!=null;cursor=Path.GetDirectoryName(cursor))
        {
            try{if((File.GetAttributes(cursor)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Reparse point or symlink rejected: "+cursor);}
            catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
        return full;
    }
    static string Relative(string root,string path)=>Path.GetRelativePath(root,path).Replace(Path.DirectorySeparatorChar,'/');
    static bool Reserved(string name)
    {
        string stem=name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&"123456789¹²³".Contains(stem[3]);
    }
    internal static string Resolve(string root,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative)||relative.Contains('\\')||relative.Contains(':')||relative.StartsWith('/')||
            relative.Split('/').Any(x=>x.Length==0||x=="."||x==".."||x.EndsWith('.')||x.EndsWith(' ')||x.Any(char.IsControl)||Reserved(x)))
            throw new InvalidDataException("Invalid archive path.");
        var path=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,Comparison))throw new InvalidDataException("Path escapes archive.");
        return SafePath(path);
    }
    static void NewDirectory(string path)
    {
        SafePath(path);if(Directory.Exists(path)||File.Exists(path))throw new IOException("Destination already exists. Choose a new folder.");
        Directory.CreateDirectory(path);SafePath(path);
    }
    static void SeparateTrees(string a,string b)
    {
        a=Path.TrimEndingDirectorySeparator(a);b=Path.TrimEndingDirectorySeparator(b);
        if(a.Equals(b,Comparison)||a.StartsWith(b+Path.DirectorySeparatorChar,Comparison)||b.StartsWith(a+Path.DirectorySeparatorChar,Comparison))
            throw new InvalidOperationException("Source and destination trees overlap.");
    }
    static (List<string> files,List<string> dirs) Inventory(string root,CancellationToken ct)
    {
        var list=new List<string>();var dirs=new List<string>();var pending=new Stack<string>();pending.Push(root);
        while(pending.TryPop(out var dir)){
            ct.ThrowIfCancellationRequested();SafePath(dir);
            foreach(var file in Directory.EnumerateFileSystemEntries(dir)){
                ct.ThrowIfCancellationRequested();var attr=File.GetAttributes(file);
                if((attr&(FileAttributes.ReparsePoint|FileAttributes.Encrypted|FileAttributes.Offline))!=0)throw new IOException("Reparse, EFS encrypted or offline file unsupported: "+file);
                var rel=Relative(root,file);Resolve(root,rel);
                if((attr&FileAttributes.Directory)!=0){dirs.Add(rel);pending.Push(file);}else{list.Add(rel);}
            }
        }
        list.Sort(Comparer);dirs.Sort(Comparer);return(list,dirs);
    }
    static async Task<BackupFile> CopyFile(string source,string dest,string relative,CancellationToken ct)
    {
        SafePath(source);SafePath(dest);
        using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,true);
        using var output=new FileStream(dest,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1024*1024,true);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);var buffer=new byte[1024*1024];long bytes=0;int n;
        while((n=await input.ReadAsync(buffer.AsMemory(),ct))!=0){await output.WriteAsync(buffer.AsMemory(0,n),ct);hash.AppendData(buffer,0,n);bytes+=n;}
        if(bytes!=input.Length)throw new IOException("Source changed during copy.");
        await output.FlushAsync(ct);output.Flush(true);output.Position=0;
        string expected=Convert.ToHexString(hash.GetHashAndReset());
        if(expected!=Convert.ToHexString(await SHA256.HashDataAsync(output,ct)))throw new IOException("Destination readback hash differs.");
        return new(relative,bytes,expected);
    }
    internal static async Task<BackupReport> CreateAsync(string source,string archive,Action? guard,IProgress<string>? progress,CancellationToken ct)
    {
        source=SafePath(source);archive=SafePath(archive);SeparateTrees(source,archive);guard?.Invoke();
        var inventory=Inventory(source,ct);
        NewDirectory(archive);var payload=Path.Combine(archive,"files");NewDirectory(payload);
        var result=new List<BackupFile>();
        foreach(var d in inventory.dirs){guard?.Invoke();Directory.CreateDirectory(Resolve(payload,d));}
        foreach(var f in inventory.files){
            ct.ThrowIfCancellationRequested();guard?.Invoke();progress?.Report("Backing up "+f);
            result.Add(await CopyFile(Resolve(source,f),Resolve(payload,f),f,ct));
        }
        var final=Inventory(source,ct);
        if(!inventory.files.SequenceEqual(final.files,Comparer)||!inventory.dirs.SequenceEqual(final.dirs,Comparer))throw new IOException("Folder contents changed while copying; archive incomplete.");
        var manifest=new BackupManifest(1,DateTime.UtcNow,result,inventory.dirs);
        guard?.Invoke();
        string pending=Path.Combine(archive,"manifest.pending");
        using(var stream=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            await JsonSerializer.SerializeAsync(stream,manifest,cancellationToken:ct);stream.Flush(true);
        }
        File.Move(pending,Path.Combine(archive,ManifestName),false);
        return new(result.Count,result.Sum(x=>x.Length),archive);
    }
    static async Task<BackupManifest> Load(string archive,CancellationToken ct)
    {
        archive=SafePath(archive);string path=SafePath(Path.Combine(archive,ManifestName));
        if(File.Exists(Path.Combine(archive,"manifest.pending")))throw new InvalidDataException("Incomplete archive.");
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>64L*1024*1024)throw new InvalidDataException("Manifest too large.");
        var m=await JsonSerializer.DeserializeAsync<BackupManifest>(stream,cancellationToken:ct);
        if(m==null||m.Version!=1||m.Files==null||m.Directories==null)throw new InvalidDataException("Invalid archive manifest.");
        var root=Path.Combine(archive,"files");var names=new HashSet<string>(Comparer);
        foreach(var d in m.Directories){Resolve(root,d);if(!names.Add(d))throw new InvalidDataException("Duplicate entry.");}
        foreach(var f in m.Files){
            if(f==null||f.Length<0||f.Sha256==null||f.Sha256.Length!=64||!f.Sha256.All(Uri.IsHexDigit))throw new InvalidDataException("Invalid file entry.");
            Resolve(root,f.Path);if(!names.Add(f.Path))throw new InvalidDataException("Duplicate entry.");
        }
        return m;
    }
    static async Task<BackupManifest> VerifyInternal(string archive,Action? guard,IProgress<string>? progress,CancellationToken ct)
    {
        archive=SafePath(archive);guard?.Invoke();var m=await Load(archive,ct);
        string payload=Path.Combine(archive,"files");var actual=Inventory(payload,ct);
        if(!actual.files.SequenceEqual(m.Files.Select(x=>x.Path).OrderBy(x=>x,Comparer),Comparer)||!actual.dirs.SequenceEqual(m.Directories.OrderBy(x=>x,Comparer),Comparer))
            throw new InvalidDataException("Missing, unexpected or renamed archive files/directories.");
        foreach(var f in m.Files){
            ct.ThrowIfCancellationRequested();guard?.Invoke();progress?.Report("Verifying "+f.Path);
            using var stream=new FileStream(Resolve(payload,f.Path),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,true);
            if(stream.Length!=f.Length||!Convert.ToHexString(await SHA256.HashDataAsync(stream,ct)).Equals(f.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Archive hash mismatch: "+f.Path);
        }
        return m;
    }
    public static async Task<BackupReport> VerifyAsync(string archive,IProgress<string>? progress,CancellationToken ct)
    {
        var m=await VerifyInternal(archive,null,progress,ct);return new(m.Files.Count,m.Files.Sum(x=>x.Length),archive);
    }
    internal static async Task<BackupReport> RestoreAsync(string archive,string destination,Action? guard,IProgress<string>? progress,CancellationToken ct)
    {
        archive=SafePath(archive);destination=SafePath(destination);SeparateTrees(archive,destination);
        guard?.Invoke();var m=await VerifyInternal(archive,guard,progress,ct);
        guard?.Invoke();NewDirectory(destination);
        foreach(var d in m.Directories){ct.ThrowIfCancellationRequested();guard?.Invoke();Directory.CreateDirectory(Resolve(destination,d));}
        foreach(var f in m.Files){
            ct.ThrowIfCancellationRequested();guard?.Invoke();progress?.Report("Restoring "+f.Path);
            var copy=await CopyFile(Resolve(Path.Combine(archive,"files"),f.Path),Resolve(destination,f.Path),f.Path,ct);
            if(copy.Length!=f.Length||!copy.Sha256.Equals(f.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Restored data differs from manifest; incomplete restore.");
        }
        guard?.Invoke();return new(m.Files.Count,m.Files.Sum(x=>x.Length),destination);
    }
}
