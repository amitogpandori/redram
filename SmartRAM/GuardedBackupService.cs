using System.IO;
namespace SmartRAM;
internal static class GuardedBackupService
{
    internal static RecoveryDestination Review(string source,string destination)
    {
        var root=Path.GetPathRoot(FileBackupArchive.SafePath(source))??throw new InvalidOperationException("No source drive.");
        if(root.Length!=3||root[1]!=':'||root[2]!='\\')throw new InvalidOperationException("Local drive paths only.");
        return RecoverySafety.Validate(root[..2],FileBackupArchive.SafePath(destination));
    }
    internal static Task<BackupReport> RunAsync(bool restore,string source,string destination,RecoveryDestination approved,IProgress<string>? progress,CancellationToken ct)
    {
        void Guard(){if(Review(source,destination)!=approved)throw new InvalidOperationException("Source/destination physical mapping changed.");}
        Guard();
        return restore?FileBackupArchive.RestoreAsync(source,destination,Guard,progress,ct):FileBackupArchive.CreateAsync(source,destination,Guard,progress,ct);
    }
}
