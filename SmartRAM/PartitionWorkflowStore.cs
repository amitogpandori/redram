using System.IO;
using System.Text.Json;

namespace SmartRAM;

internal static class PartitionWorkflowStore
{
    static string Folder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RED RAM","PartitionWorkflow");
    static string Active=>Path.Combine(Folder,"approved-transfer.json");
    internal static TransferTicket? Load()
    {
        if(!File.Exists(Active))return null;
        return JsonSerializer.Deserialize<TransferTicket>(File.ReadAllText(Active))??throw new InvalidOperationException("Saved workflow unreadable; review manually.");
    }
    internal static void SaveNew(TransferTicket ticket)
    {
        Directory.CreateDirectory(Folder);
        using var f=new FileStream(Active,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(f,ticket,new JsonSerializerOptions{WriteIndented=true});f.Flush(true);
    }
    internal static void Archive(TransferTicket ticket,WorkflowStage stage)
    {
        if(stage is not (WorkflowStage.Completed or WorkflowStage.Archived))throw new InvalidOperationException("Invalid terminal stage.");
        var active=Load();
        if(active?.Id!=ticket.Id || active.Stage!=WorkflowStage.AwaitingOffline)throw new InvalidOperationException("Saved approval changed.");
        Directory.CreateDirectory(Folder);
        var path=Path.Combine(Folder,$"{ticket.Id:N}-{stage}.json");
        using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            JsonSerializer.Serialize(f,ticket with{Stage=stage},new JsonSerializerOptions{WriteIndented=true});f.Flush(true);
        }
        File.Delete(Active);
    }
}
