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
