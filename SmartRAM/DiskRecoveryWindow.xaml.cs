using System.Windows;
namespace SmartRAM;
using System.Text;
using System.IO;
public partial class DiskRecoveryWindow:Window{
 CancellationTokenSource? cts;DiskRecoveryAssessment? assessment;bool busy;
 void SetBusy(bool running){busy=running;DriveBox.IsEnabled=ScanButton.IsEnabled=StructureButton.IsEnabled=ImageButton.IsEnabled=FilesButton.IsEnabled=BackupButton.IsEnabled=DiskImageButton.IsEnabled=!running;RepairButton.IsEnabled=false;CancelButton.IsEnabled=running;}
 bool ApproveDestination(string drive,string path,string task){
  try{var placement=RecoverySafety.Validate(drive,path);return MessageBox.Show(this,$"{task} from {drive} (physical disk {placement.Source.DiskNumber}) to {path} (physical disk {placement.Destination.DiskNumber}).\nSource remains read-only; destination receives new files only. Continue?","Approve recovery plan",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;}
  catch(Exception ex){Status.Text=ex.Message;return false;}
 }
 public DiskRecoveryWindow(){InitializeComponent();DriveBox.ItemsSource=DiskRecoveryEngine.CandidateDrives();if(DriveBox.Items.Count>0)DriveBox.SelectedIndex=0;}
 async void Scan_Click(object s,RoutedEventArgs e){
  if(busy||DriveBox.SelectedItem is not string drive)return;cts?.Cancel();cts=new();SetBusy(true);Status.Text="Automatic recovery started — diagnosing safely…";Output.Text="";
  try{
   assessment=await DiskRecoveryEngine.AnalyzeAsync(drive,cts.Token);
   var decision=DiskRecoveryEngine.Decide(assessment);
   Headline.Text=$"{assessment.Drive} · {assessment.Confidence} confidence · {decision.Action}";
   Details.Text=$"Filesystem: {assessment.FileSystem}\nLabel: {assessment.VolumeLabel}\nCapacity: {assessment.Capacity/1073741824d:F1} GB\nAccessible: {assessment.Accessible}\nPhysical disk: {assessment.PhysicalDisk}\nHardware status: {assessment.Health}\nBitLocker locked: {assessment.BitLockerLocked}\n\nDetected problem: {assessment.Problem}\n\nAutomatic path: {decision.Action}\nWhy: {decision.Reason}";
   Evidence.Text=assessment.Evidence;Status.Text="RED RAM selected the safest recovery path automatically…";
   var result=await DiskRecoveryEngine.ExecuteAutomaticAsync(assessment,cts.Token);Output.Text=result.Message;
   if(result.Started){Status.Text="Automatic targeted repair completed. Source was never formatted.";Headline.Text=$"{assessment.Drive} · repair completed";}
   else if(decision.Action==AutoRecoveryAction.ReadOnlyScan){Status.Text="Read-only verification complete. Write repair quarantined pending restore validation.";}
   else if(decision.Action==AutoRecoveryAction.NeedsDestination){Status.Text="Source protected — file recovery requires a different destination drive.";}
   else Status.Text="Automatic diagnosis complete — unsafe writes were blocked.";
  }catch(OperationCanceledException){Status.Text="Recovery cancelled. No further disk changes were made.";}catch(Exception ex){Status.Text="Recovery stopped safely.";Output.Text=ex.Message;}finally{SetBusy(false);}
 }
 async void Structure_Click(object s,RoutedEventArgs e){
  if(busy||DriveBox.SelectedItem is not string drive)return;cts?.Cancel();cts=new();SetBusy(true);
  try{
   var basic=DiskRecoveryEngine.InspectPartitionStructures(drive);var gpt=AdvancedRecoveryEngine.InspectGpt(drive);var mbr=AdvancedRecoveryEngine.InspectMbr(drive);
   Status.Text="Deep partition scan running read-only…";var progress=new Progress<RecoveryProgress>(p=>Status.Text=p.TotalBytes>0?$"Deep partition scan {p.BytesProcessed*100d/p.TotalBytes:F1}%":p.Stage);
   var hits=await AdvancedRecoveryEngine.DeepPartitionScanAsync(drive,progress,cts.Token);
   var sb=new StringBuilder();sb.AppendLine(basic.Summary);sb.AppendLine(gpt.Evidence);foreach(var p in mbr)sb.AppendLine($"MBR {p.Index}: type 0x{p.Type:X2}, start LBA {p.StartLba}, sectors {p.SectorCount}, bootable {p.Bootable}");foreach(var h in hits)sb.AppendLine($"Candidate: {h.FileSystem} at byte {h.Offset} · confidence {h.Score}% · {h.Evidence}");Output.Text=sb.ToString();Status.Text=$"Partition analysis complete · {hits.Count} filesystem candidate(s) · source unchanged.";
  }catch(OperationCanceledException){Status.Text="Partition scan cancelled safely.";}catch(Exception ex){Status.Text="Partition scan stopped safely.";Output.Text=ex.Message;}finally{SetBusy(false);}
 }
 void Files_Click(object s,RoutedEventArgs e){if(busy||DriveBox.SelectedItem is not string drive)return;var dlg=new Microsoft.Win32.SaveFileDialog{Title="Choose recovery destination",Filter="Recovery destination marker (*.redram)|*.redram",FileName="Recovered-Files.redram"};if(dlg.ShowDialog()!=true)return;var recoveryFolder=Path.Combine(Path.GetDirectoryName(dlg.FileName)!,"RED-RAM-Recovered-Files-"+Guid.NewGuid().ToString("N"));if(!ApproveDestination(drive,recoveryFolder,"Recover candidate files"))return;cts?.Cancel();cts=new();SetBusy(true);var p=new Progress<RecoveryProgress>(x=>Status.Text=x.TotalBytes>0?$"Deep recovery {x.BytesProcessed*100d/x.TotalBytes:F1}%":x.Stage);_=RunFilesAsync(drive,recoveryFolder,p,cts.Token);}
 async Task RunFilesAsync(string drive,string dest,IProgress<RecoveryProgress> p,CancellationToken ct){try{var r=await DiskRecoveryEngine.DeepRecoverFilesAsync(drive,dest,p,ct);Output.Text=r.Message;Status.Text=r.Completed?"Deep recovery scan completed.":"Recovery stopped safely.";}finally{SetBusy(false);}}
 void Image_Click(object s,RoutedEventArgs e){
  if(busy||DriveBox.SelectedItem is not string drive)return;var dlg=new Microsoft.Win32.SaveFileDialog{Title="Save RED RAM recovery image",Filter="Raw disk image (*.img)|*.img",FileName=$"RED-RAM-{drive.Replace(":","")}-recovery.img"};if(dlg.ShowDialog()!=true||!ApproveDestination(drive,dlg.FileName,"Create rescue image"))return;
  cts?.Cancel();cts=new();SetBusy(true);Status.Text="Creating read-only recovery image…";
  var progress=new Progress<RecoveryProgress>(p=>{Status.Text=p.TotalBytes>0?$"Imaging {p.BytesProcessed*100d/p.TotalBytes:F1}% · read errors {p.ReadErrors}":p.Stage;});
  _=RunImageAsync(drive,dlg.FileName,progress,cts.Token);
 }
 async Task RunImageAsync(string drive,string path,IProgress<RecoveryProgress> progress,CancellationToken ct){
  try{var r=await DiskRecoveryEngine.CreateRecoveryImageAsync(drive,path,progress,ct);Output.Text=r.Message;Status.Text=r.Completed?"Recovery image completed and source remained read-only.":"Recovery image stopped safely.";}catch(Exception ex){Output.Text=ex.Message;Status.Text="Imaging stopped safely.";}finally{SetBusy(false);}
 }
 void DiskImage_Click(object s,RoutedEventArgs e){if(!busy)new DiskImageWindow{Owner=this}.ShowDialog();}
 void Backup_Click(object s,RoutedEventArgs e){if(!busy)new FileBackupWindow{Owner=this}.ShowDialog();}
 void Cancel_Click(object s,RoutedEventArgs e){cts?.Cancel();CancelButton.IsEnabled=false;Status.Text="Stopping scan safely…";}
 void Repair_Click(object s,RoutedEventArgs e){Status.Text="Write repair quarantined until external image restore verification and shared write approval are validated.";}
 protected override void OnClosing(System.ComponentModel.CancelEventArgs e){if(busy){e.Cancel=true;Status.Text="Cancel and wait for recovery to stop before closing.";}base.OnClosing(e);}
 protected override void OnClosed(EventArgs e){cts?.Cancel();cts?.Dispose();base.OnClosed(e);}
}
