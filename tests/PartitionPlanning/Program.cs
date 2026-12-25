using SmartRAM;
const long G=PartitionPlanner.GiB;
PartitionEntry Make(int number,string letter,long offset,long size,long free)=>new(){
 DiskNumber=0,PartitionNumber=number,DiskId="disk",PartitionId="part"+number,DiskHealth="Healthy",Style="GPT",Bus="NVMe",Letter=letter,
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
