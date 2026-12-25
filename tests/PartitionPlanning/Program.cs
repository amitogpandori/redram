using SmartRAM;
const long G=PartitionPlanner.GiB;
PartitionEntry Make(int number,string letter,long offset,long size,long free)=>new(){
 DiskNumber=0,PartitionNumber=number,DiskId="disk",DiskSize=512*G,DiskOperational="Online",VolumeOperational="OK",DirtyState="Clean",PartitionId="part"+number,DiskHealth="Healthy",Style="GPT",Bus="NVMe",Letter=letter,
 GptType=PartitionPlanner.BasicData,FileSystem="NTFS",Health="Healthy",Encryption="Decrypted",Offset=offset,Size=size,Free=free,Min=size-free+G,Max=size
};
var c=Make(3,"C",G,182*G,34*G);
var recovery=Make(4,"",183*G,G,0);recovery.GptType=PartitionPlanner.Recovery;
var d=Make(5,"D",184*G,293*G,186*G);
var all=new[]{c,recovery,d};
void Check(bool value,string message){if(!value)throw new Exception(message);Console.WriteLine("PASS "+message);}
var plan=PartitionPlanner.Transfer(c,d,all,100*G);
Check(plan.Allowed&&plan.Offline&&plan.NewSize==282*G&&plan.Message.Contains("102400 MiB")&&plan.Message.Contains("#4"),"HP Victus recovery-interposed transfer");
Check(!PartitionPlanner.Resize(c,100*G).Allowed,"No adjacent space");
Check(PartitionPlanner.Resize(d,-100*G).Allowed,"Native donor shrink within bounds");
c.Max=282*G;
Check(PartitionPlanner.Resize(c,100*G).Allowed,"Native extension with sufficient adjacent space");
Check(!PartitionPlanner.Transfer(c,d,all,180*G).Allowed,"Reserve capacity floor");
d.Encryption="Unknown";Check(!PartitionPlanner.Transfer(c,d,all,100*G).Allowed,"Unknown encryption");d.Encryption="Decrypted";
d.DiskId="other";Check(!PartitionPlanner.Transfer(c,d,all,100*G).Allowed,"Different disk identity");d.DiskId="disk";
recovery.GptType="wrong";Check(!PartitionPlanner.Transfer(c,d,all,100*G).Allowed,"Unexpected partition");recovery.GptType=PartitionPlanner.Recovery;
d.Protected=true;Check(!PartitionPlanner.Resize(d,-100*G).Allowed,"Protected partition blocked");d.Protected=false;
d.Min=250*G;Check(!PartitionPlanner.Transfer(c,d,all,100*G).Allowed,"Donor minimum bound");
Check(!PartitionPlanner.Resize(c,long.MaxValue).Allowed,"Overflow/unaligned request blocked");
Check(!PartitionPlanner.Resize(c,0).Allowed,"Zero change rejected");
c.DiskReadOnly=true;Check(!PartitionPlanner.Resize(c,G).Allowed,"Read-only disk");

c.DiskReadOnly=false;
c.DirtyState="Dirty";Check(!PartitionPlanner.Resize(c,G).Allowed,"Dirty filesystem blocked");
c.DirtyState="Unknown";Check(!PartitionPlanner.Resize(c,G).Allowed,"Unknown filesystem state blocked");
c.DirtyState="Clean";c.DiskOperational="Degraded";Check(!PartitionPlanner.Resize(c,G).Allowed,"Degraded disk blocked");c.DiskOperational="Online";
c.VolumeOperational="Unknown";Check(!PartitionPlanner.Resize(c,G).Allowed,"Unknown volume state blocked");c.VolumeOperational="OK";
c.DiskClustered=true;Check(!PartitionPlanner.Resize(c,G).Allowed,"Clustered storage blocked");c.DiskClustered=false;
d.Min=107*G;d.DiskSize=500*G;Check(!PartitionPlanner.Transfer(c,d,all,100*G).Allowed,"Mismatched disk capacity blocked");d.DiskSize=512*G;
recovery.Offset=c.Offset+c.Size-G;Check(!PartitionPlanner.Transfer(c,d,all,100*G).Allowed,"Overlapping layout blocked");recovery.Offset=183*G;
Check(!PartitionPlanner.Transfer(c,d,new[]{c,recovery},100*G).Allowed,"Incomplete inventory blocked");
var clone=Make(6,"E",G,10*G,5*G);clone.DiskNumber=1;Check(!PartitionPlanner.Transfer(c,d,new[]{c,recovery,d,clone},100*G).Allowed,"Duplicate disk ID blocked");
c.DiskSize=200*G;Check(!PartitionPlanner.Resize(c,100*G).Allowed,"Resize beyond physical capacity blocked");

// Goal-driven approvals and exact post-offline geometry.
c.DiskSize=512*G;c.Max=c.Size;d.Min=107*G;
var native=PartitionWorkflow.Build(PartitionGoal.Extend,ExecutionMethod.Recommended,c,null,all,G);
Check(!native.Allowed,"Wizard refuses native extension without adjacent space");
var offlinePlan=PartitionWorkflow.Build(PartitionGoal.Transfer,ExecutionMethod.Recommended,c,d,all,100*G);
Check(offlinePlan.Allowed&&offlinePlan.Offline&&offlinePlan.Steps.Count==5,"Wizard selects offline method and shows steps");
Check(!PartitionWorkflow.Build(PartitionGoal.Transfer,ExecutionMethod.WindowsOnly,c,d,all,100*G).Allowed,"Windows-only method cannot silently switch offline");
Check(PartitionWorkflow.Build(PartitionGoal.Diagnose,ExecutionMethod.Recommended,null,null,all,0).Allowed,"Read-only diagnosis");
var winreText="Windows RE status: Enabled\nWindows RE location: "+@"\?\GLOBALROOT\device\harddisk0\partition4\Recovery\WindowsRE";
var winre=PartitionWorkflow.VerifyWinRE(winreText,all);
Check(winre.Allowed&&winre.PartitionId==recovery.PartitionId,"WinRE status and GPT recovery identity verified");
Check(!PartitionWorkflow.VerifyWinRE(winreText.Replace("Enabled","Disabled"),all).Allowed,"Disabled WinRE blocked");
Check(!PartitionWorkflow.VerifyWinRE("Unknown locale/status",all).Allowed,"Unrecognized WinRE status blocked");
var ticket=PartitionWorkflow.CreateTicket(c,d,all,100*G,winre);
Check(!PartitionWorkflow.Verify(ticket,all).Allowed,"Resume blocked before offline move");
var nextC=Make(3,"C",G,182*G,34*G);nextC.Max=282*G;
var nextR=Make(4,"",283*G,G,0);nextR.GptType=PartitionPlanner.Recovery;
var nextD=Make(5,"D",284*G,193*G,86*G);
var moved=new[]{nextC,nextR,nextD};
Check(!PartitionWorkflow.SameLayout(all,moved,"disk"),"Changed layout detected between review and approval");
Check(PartitionWorkflow.SameLayout(all,all,"disk"),"Unchanged reviewed layout accepted");
Check(PartitionWorkflow.VerifyWinRE(winreText,moved,ticket).Allowed,"WinRE identity preserved after move");
var resume=PartitionWorkflow.Verify(ticket,moved);
Check(resume.Allowed&&!resume.AlreadyComplete&&resume.NewSize==282*G,"Exact offline layout permits final native extension");
nextD.PartitionId="different";Check(!PartitionWorkflow.Verify(ticket,moved).Allowed,"Recreated donor rejected");nextD.PartitionId=d.PartitionId;
nextR.Offset+=G;Check(!PartitionWorkflow.Verify(ticket,moved).Allowed,"Incorrect recovery movement rejected");nextR.Offset-=G;
nextC.Size=282*G;nextC.Max=282*G;nextC.Free=134*G;
Check(PartitionWorkflow.Verify(ticket,moved).AlreadyComplete,"Already completed exact geometry avoids another write");
Check(!PartitionWorkflow.Verify(ticket with{Stage=WorkflowStage.Completed},moved).Allowed,"Completed approval cannot be replayed");

// Phase 1 physical-disk destination safety.
var volA=new RecoveryVolume("volA",1,G,2*G);var volB=new RecoveryVolume("volB",1,3*G,2*G);var volC=new RecoveryVolume("volC",2,G,2*G);
Check(!RecoverySafety.IsSeparate(volA,volB),"Different letters/volumes on same physical disk blocked");
Check(RecoverySafety.IsSeparate(volA,volC),"Independent physical disks accepted");
var extent=new byte[32];BitConverter.GetBytes(1u).CopyTo(extent,0);BitConverter.GetBytes(2).CopyTo(extent,8);BitConverter.GetBytes(G).CopyTo(extent,16);BitConverter.GetBytes(2*G).CopyTo(extent,24);
Check(RecoverySafety.ParseSingleExtent(extent,32,"volC")==volC,"Win32 extent decoding");
BitConverter.GetBytes(2u).CopyTo(extent,0);bool multiBlocked=false;
try{RecoverySafety.ParseSingleExtent(extent,32,"multi");}catch(InvalidOperationException){multiBlocked=true;}
Check(multiBlocked,"Unknown/spanned volume blocked");
// Phase 2 plans: blank create, split, label, drive letter, delete approval and safe review.
var diskForTools=new[]{c,recovery,d};
c.IsBoot=true;
var create=PartitionMaintenance.Build(MaintenanceAction.Create,d,diskForTools,10*G,"");
Check(create.Allowed&&create.Executable&&create.Offset>=d.Offset+d.Size,"New partition uses aligned free extent");
Check(!PartitionMaintenance.Build(MaintenanceAction.Delete,c,diskForTools,0,"").Allowed,"System/boot deletion forbidden");
var split=PartitionMaintenance.Build(MaintenanceAction.Split,d,diskForTools,10*G,"");
Check(split.Allowed&&split.Offset==d.Offset+d.Size-10*G,"Split uses freed end of selected partition");
Check(PartitionMaintenance.Build(MaintenanceAction.Label,d,diskForTools,0,"MOVIES").Executable,"Safe label plan");
Check(!PartitionMaintenance.Build(MaintenanceAction.Letter,d,diskForTools,0,"C").Allowed,"Occupied/system drive letter blocked");
Check(PartitionMaintenance.Build(MaintenanceAction.Letter,d,diskForTools,0,"M").Executable,"Unused letter plan");
var deletion=PartitionMaintenance.Build(MaintenanceAction.Delete,d,diskForTools,0,"");
Check(deletion.Allowed&&deletion.Confirmation=="DELETE D:","Exact destructive confirmation");
Check(!PartitionMaintenance.Build(MaintenanceAction.AlignmentCheck,d,diskForTools,0,"").Executable,"Alignment scan read-only");
Check(!PartitionMaintenance.Build(MaintenanceAction.HidePreview,d,diskForTools,0,"").Executable,"Visibility changes not yet executable");

// Phase 3: media formats (no real disk access here).
var usb=Make(1,"E",G,117*G,100*G);usb.Bus="USB";usb.DiskNumber=5;usb.DiskId="usb";usb.DiskSerial="serial";usb.VolumeId="vol-usb";usb.Style="MBR";usb.MbrType=7;usb.PartitionId="";
Check(MediaFormatPlanner.Build(usb,new[]{usb},"exFAT","media").Allowed,"117 GiB USB exFAT preview");
Check(!MediaFormatPlanner.Build(usb,new[]{usb},"FAT32","MEDIA").Allowed,"Large FAT32 blocked");
Check(!MediaFormatPlanner.Build(usb,new[]{usb},"NTFS","invalid;cmd").Allowed,"Unsafe label rejected");
usb.Size=16*G;Check(MediaFormatPlanner.Build(usb,new[]{usb},"FAT32","TV").Allowed,"Small FAT32 preview");
usb.IsBoot=true;Check(!MediaFormatPlanner.Build(usb,new[]{usb},"NTFS","MEDIA").Allowed,"Boot format blocked");usb.IsBoot=false;
usb.Encryption="Unknown";Check(!MediaFormatPlanner.Build(usb,new[]{usb},"exFAT","MEDIA").Allowed,"Unknown encryption blocked");usb.Encryption="Decrypted";
usb.Bus="NVMe";Check(!MediaFormatPlanner.Build(usb,new[]{usb},"NTFS","MEDIA").Allowed,"Internal formatting blocked");usb.Bus="USB";
var cloneUsb=Make(2,"F",18*G,2*G,G);cloneUsb.DiskNumber=usb.DiskNumber;cloneUsb.DiskId=usb.DiskId;
Check(!MediaFormatPlanner.Build(usb,new[]{usb,cloneUsb},"NTFS","MEDIA").Allowed,"Multi-partition USB blocked");
bool traversal=false;try{FileBackupArchive.Resolve(Path.GetTempPath(),"../outside");}catch(InvalidDataException){traversal=true;}
Check(traversal,"Malicious archive traversal rejected");
// Phase 4: real file archive/verify/restore solely in a new temporary directory.
var temp=Path.Combine(Path.GetTempPath(),"redram-archive-test-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try{
    var source=Path.Combine(temp,"source");Directory.CreateDirectory(Path.Combine(source,"empty"));Directory.CreateDirectory(Path.Combine(source,"nested"));
    var data=new byte[]{1,4,7,99};File.WriteAllBytes(Path.Combine(source,"nested","test.bin"),data);
    var archive=Path.Combine(temp,"archive");var restore=Path.Combine(temp,"restore");
    var result=await FileBackupArchive.CreateAsync(source,archive,null,null,CancellationToken.None);
    Check(result.Files==1&&result.Bytes==4,"Real file archive created and readback verified");
    Check((await FileBackupArchive.VerifyAsync(archive,null,CancellationToken.None)).Files==1,"Archive manifest verified");
    await FileBackupArchive.RestoreAsync(archive,restore,null,null,CancellationToken.None);
    Check(File.ReadAllBytes(Path.Combine(restore,"nested","test.bin")).SequenceEqual(data)&&Directory.Exists(Path.Combine(restore,"empty")),"Real restore preserves bytes and empty directory");
    bool overwrite=false;try{await FileBackupArchive.RestoreAsync(archive,restore,null,null,CancellationToken.None);}catch(IOException){overwrite=true;}
    Check(overwrite&&File.ReadAllBytes(Path.Combine(restore,"nested","test.bin")).SequenceEqual(data),"Restore overwrite refused");
    File.WriteAllBytes(Path.Combine(archive,"files","nested","test.bin"),new byte[]{1,4,7,98});
    bool corrupt=false;try{await FileBackupArchive.VerifyAsync(archive,null,CancellationToken.None);}catch(InvalidDataException){corrupt=true;}
    Check(corrupt,"Corrupted backup rejected");
    string failedRestore=Path.Combine(temp,"failed");bool stopped=false;try{await FileBackupArchive.RestoreAsync(archive,failedRestore,null,null,CancellationToken.None);}catch(InvalidDataException){stopped=true;}
    Check(stopped&&!Directory.Exists(failedRestore),"Corruption blocks restore before creating output");
}finally{Directory.Delete(temp,true);}
// Phase 5: projected and ordered batch planning, never touching real disks.
var batch=PartitionQueue.Build(all,new[]{
    new QueueRequest(d.DiskId,d.PartitionId,QueueAction.Rename,"VIDEOS",0),
    new QueueRequest(d.DiskId,d.PartitionId,QueueAction.DriveLetter,"M",0),
    new QueueRequest(d.DiskId,d.PartitionId,QueueAction.Shrink,"",10*G)});
Check(batch.Allowed&&batch.Steps.Count==3&&batch.Steps[2].Expected.Letter=="M"&&batch.Steps[2].Result.Size==d.Size-10*G,"Ordered label/letter/shrink projections");
Check(d.Letter=="D"&&d.VolumeLabel!="VIDEOS","Queue preview does not mutate inventory");
Check(!PartitionQueue.Build(all,new[]{new QueueRequest(c.DiskId,c.PartitionId,QueueAction.Shrink,"",G)}).Allowed,"System volume queue blocked");
Check(!PartitionQueue.Build(all,new[]{new QueueRequest(d.DiskId,d.PartitionId,QueueAction.Shrink,"",G),new QueueRequest(d.DiskId,d.PartitionId,QueueAction.Shrink,"",G)}).Allowed,"Repeated resize in same batch blocked");
var projected=PartitionQueue.Copy(all);PartitionQueue.ApplyExpected(projected,batch.Steps[0]);
Check(!PartitionQueue.SameState(projected,all,d.DiskId),"Unexpected label change detectable in batch");
// Phase 6: real readback on a synthetic image with manifest and corruption rejection.
var imageLab=Path.Combine(Path.GetTempPath(),"redram-imagetest-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(imageLab);
try{
    string image=Path.Combine(imageLab,"disk.img");var sample=new byte[]{18,21,45,99};await File.WriteAllBytesAsync(image,sample);
    string digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(sample));
    await File.WriteAllTextAsync(image+".manifest.json",System.Text.Json.JsonSerializer.Serialize(new{Version=2,Kind="PhysicalDisk",SourceLength=4,BytesCopied=4,ReadErrors=0,StreamSha256=digest,FileSha256=digest,VerifiedStreamCopy=true,LiveDisk=true,RestoreVerified=false}));
    Check((await DiskImageVerification.VerifyAsync(image,null,CancellationToken.None)).Bytes==4,"Independent disk image hash verification");
    await File.WriteAllBytesAsync(image,new byte[]{18,21,45,98});bool imageCorrupt=false;
    try{await DiskImageVerification.VerifyAsync(image,null,CancellationToken.None);}catch(InvalidDataException){imageCorrupt=true;}
    Check(imageCorrupt,"Corrupt disk image refused");
    Check(DiskImageVerification.MigrationReview(d,c,all).StartsWith("Blocked"),"Same disk migration blocked");
}finally{Directory.Delete(imageLab,true);}
var progressXml="#< CLIXML\r\n<Objs xmlns=\"http://schemas.microsoft.com/powershell/2004/04\"><Obj S=\"progress\"><MS/></Obj></Objs>";
Check(PowerShellOutput.IsProgressOnly(progressXml),"PowerShell progress-only stderr accepted");
Check(!PowerShellOutput.IsProgressOnly(progressXml.Replace("S=\"progress\"","S=\"error\"")),"PowerShell error stderr remains a blocker");
Check(!PowerShellOutput.IsProgressOnly(progressXml+"\nreal error"),"Mixed stderr remains a blocker");
// Phase 7: visibility planner and stable identity restore.
var visibleDisk=PartitionQueue.Copy(all);var v=visibleDisk.Single(x=>x.Letter=="D");v.PartitionId=Guid.NewGuid().ToString("B");v.VolumeId="test-volume";
Check(VisibilityPlanner.Block(v,visibleDisk)==null,"Eligible visibility plan");
var visTicket=new VisibilityTicket(v,PartitionQueue.Copy(visibleDisk).ToArray());
var noLetter=PartitionQueue.Copy(visibleDisk);noLetter.Single(x=>x.PartitionId==v.PartitionId).Letter="";
Check(VisibilityPlanner.CanRestore(visTicket,noLetter),"Identity-based letter restoration plan");
noLetter.Single(x=>x.Letter=="C").Letter="D";
Check(!VisibilityPlanner.CanRestore(visTicket,noLetter),"Occupied original drive letter blocks restore");
// Phase 8: actual raw payload -> new fixed VHD file, footer, no overwrite, interruption.
var vhdLab=Path.Combine(Path.GetTempPath(),"redram-vhd-restore-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(vhdLab);
try{
    var raw=Path.Combine(vhdLab,"disk.img");var output=Path.Combine(vhdLab,"restored.vhd");
    var payload=new byte[4*1024*1024];new Random(43).NextBytes(payload);await File.WriteAllBytesAsync(raw,payload);
    string digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
    await File.WriteAllTextAsync(raw+".manifest.json",System.Text.Json.JsonSerializer.Serialize(new{Version=2,Kind="PhysicalDisk",LogicalSectorSize=512,SourceLength=payload.Length,BytesCopied=payload.Length,ReadErrors=0,StreamSha256=digest,FileSha256=digest,VerifiedStreamCopy=true,LiveDisk=true,RestoreVerified=false}));
    await FixedVhdRestore.RestoreAsync(raw,output,null,null,CancellationToken.None);
    byte[] actual=await File.ReadAllBytesAsync(output);
    Check(actual.Length==payload.Length+512&&actual.AsSpan(0,payload.Length).SequenceEqual(payload),"Fixed VHD payload restored byte for byte");
    var footer=actual[^512..];uint expectedChecksum=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(footer.AsSpan(64,4));Array.Clear(footer,64,4);
    Check(System.Text.Encoding.ASCII.GetString(footer,0,8)=="conectix"&&expectedChecksum==~(uint)footer.Sum(x=>(int)x),"VHD footer cookie and checksum");
    bool overwriteBlocked=false;try{await FixedVhdRestore.RestoreAsync(raw,output,null,null,CancellationToken.None);}catch(IOException){overwriteBlocked=true;}
    Check(overwriteBlocked,"VHD overwrite blocked");
    var cancelled=Path.Combine(vhdLab,"cancel.vhd");using var cancellation=new CancellationTokenSource();
    bool interrupted=false;int calls=0;
    try{await FixedVhdRestore.RestoreAsync(raw,cancelled,()=>{if(++calls==3)cancellation.Cancel();},null,cancellation.Token);}catch(OperationCanceledException){interrupted=true;}
    Check(interrupted&&!File.Exists(cancelled),"Interrupted VHD restore never publishes final file");
}finally{Directory.Delete(vhdLab,true);}
