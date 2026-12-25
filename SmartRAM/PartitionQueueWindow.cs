using System.Windows;
using System.Windows.Controls;
namespace SmartRAM;
public sealed class PartitionQueueWindow:Window
{
    readonly ComboBox target=new(){DisplayMemberPath=nameof(PartitionEntry.Display),MinWidth=240};
    readonly ComboBox action=new(){ItemsSource=new[]{"Rename volume","Change drive letter","Shrink NTFS","Extend NTFS"},SelectedIndex=0,MinWidth=150};
    readonly TextBox value=new(){Width=120},typed=new(){Width=110};
    readonly Button scan=new(){Content="Scan / reset"},add=new(){Content="Add to queue"},remove=new(){Content="Remove last"},preview=new(){Content="Review queue"},run=new(){Content="Approve batch",IsEnabled=false},stop=new(){Content="Stop after current step",IsEnabled=false};
    readonly CheckBox backup=new(){Content="Independently verified backup and reviewed all steps."};
    readonly TextBox output=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    List<PartitionEntry> initial=new();readonly List<QueueRequest> requests=new();QueuePreview? approved;CancellationTokenSource? cts;bool busy;
    public PartitionQueueWindow(){
        Title="RED RAM · Operation queue";Width=900;Height=600;MinWidth=650;MinHeight=480;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        if(Application.Current.TryFindResource("RedRamWindow") is Style style)Style=style;
        var root=new DockPanel{Margin=new Thickness(20)};Content=root;var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="Plan a native operation batch",FontSize=25,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="Choose data partition and action. Enter label, new letter, or whole GiB. Destructive and offline operations cannot be queued. Stop only between operations, not during a write.",TextWrapping=TextWrapping.Wrap});
        var row=new WrapPanel();foreach(var c in new Control[]{target,action,value,add,remove,scan,preview}){c.Margin=new Thickness(0,6,8,6);row.Children.Add(c);}top.Children.Add(row);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var bottom=new StackPanel();bottom.Children.Add(backup);var bar=new WrapPanel();bar.Children.Add(new TextBlock{Text="Type RUN BATCH: "});bar.Children.Add(typed);bar.Children.Add(run);bar.Children.Add(stop);bottom.Children.Add(bar);DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);root.Children.Add(output);
        scan.Click+=async(_,_)=>await Scan();add.Click+=(_,_)=>Add();remove.Click+=(_,_)=>{if(requests.Count>0)requests.RemoveAt(requests.Count-1);Review();};preview.Click+=(_,_)=>Review();run.Click+=async(_,_)=>await Run();stop.Click+=(_,_)=>{cts?.Cancel();stop.IsEnabled=false;};
        typed.TextChanged+=(_,_)=>Update();backup.Checked+=(_,_)=>Update();backup.Unchecked+=(_,_)=>Update();
        Loaded+=async(_,_)=>await Scan();Closing+=(_,e)=>{if(busy)e.Cancel=true;};
    }
    void Invalidate(){approved=null;typed.Text="";backup.IsChecked=false;Update();}
    void Update()=>run.IsEnabled=!busy&&approved is {Allowed:true}&&typed.Text=="RUN BATCH"&&backup.IsChecked==true&&PartitionWindowsService.IsAdmin()&&PartitionWindowsService.PowerBlock()==null&&PartitionWindowsService.PendingBlock()==null;
    void Busy(bool b){busy=b;foreach(var c in new Control[]{target,action,value,scan,add,remove,preview,typed,backup})c.IsEnabled=!b;stop.IsEnabled=b;Update();}
    async Task Scan(){if(busy)return;Invalidate();requests.Clear();Busy(true);stop.IsEnabled=false;try{
        if(PartitionWorkflowStore.Load()!=null)throw new InvalidOperationException("Offline transfer pending.");
        initial=await PartitionWindowsService.ScanAsync();target.ItemsSource=initial.Where(x=>PartitionPlanner.Guard(x)==null&&!x.IsBoot&&!x.IsSystem&&x.Letter!="C").ToList();target.SelectedIndex=target.Items.Count>0?0:-1;output.Text="Select an eligible data volume. Queue is empty.";
    }catch(Exception ex){output.Text=ex.Message;}finally{Busy(false);}}
    void Add(){
        if(busy||target.SelectedItem is not PartitionEntry p)return;Invalidate();
        var kind=(QueueAction)action.SelectedIndex;long amount=0;
        if(kind is QueueAction.Shrink or QueueAction.Extend){if(!int.TryParse(value.Text,out int gb)||gb<1||gb>16384){output.Text="Enter 1–16384 GiB.";return;}amount=gb*PartitionPlanner.GiB;}
        var request=new QueueRequest(p.DiskId,p.PartitionId,kind,value.Text,amount);
        requests.Add(request);var proposed=PartitionQueue.Build(initial,requests);if(!proposed.Allowed){requests.RemoveAt(requests.Count-1);output.Text="Not added: "+proposed.Message;return;}Review();
    }
    void Review(){Invalidate();approved=PartitionQueue.Build(initial,requests);output.Text=approved.Message+"\n\n"+string.Join("\n",approved.Steps.Select((s,i)=>$"{i+1}. {s.Description}"));Update();}
    async Task Run(){
        if(busy||approved is not {Allowed:true} plan||!run.IsEnabled)return;
        if(MessageBox.Show(this,output.Text,"Approve exact batch?",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Busy(true);cts=new();try{output.Text=await PartitionQueueService.RunAsync(initial,plan,new Progress<string>(s=>output.Text=s),cts.Token);}
        catch(Exception ex){output.Text=ex.Message;}finally{cts.Dispose();cts=null;requests.Clear();initial.Clear();target.ItemsSource=null;Invalidate();Busy(false);}
    }
}
