using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SmartRAM;

public sealed class PartitionMaintenanceWindow : Window
{
    readonly ComboBox action=new(){ItemsSource=new[]{"Create unformatted partition","Split data partition","Rename volume","Change drive letter","Delete data partition","Merge (review only)","Check 4K / MiB alignment","Hide/unhide (use visibility tool)"},SelectedIndex=0,MinWidth=220};
    readonly ComboBox target=new(){DisplayMemberPath=nameof(PartitionEntry.Display),MinWidth=220};
    readonly ComboBox donor=new(){DisplayMemberPath=nameof(PartitionEntry.Display),MinWidth=180};
    readonly TextBox size=new(){Text="10",Width=80};
    readonly Slider amountSlider=new(){Minimum=1,Maximum=200,Value=10,TickFrequency=1,IsSnapToTickEnabled=true,Width=180};
    readonly TextBox value=new(){Width=150};
    readonly TextBox typed=new(){Width=180};
    readonly CheckBox backup=new(){Content="Verified external backup; I understand the exact proposed operation."};
    readonly Button advancedReview=new(){Content="Advanced conversion review"};
    readonly Button visibility=new(){Content="Hide / restore letter"};
    readonly Button queue=new(){Content="Operation queue"};
    readonly Button media=new(){Content="USB / health / backup"};
    readonly Button scan=new(){Content="Scan disk"};
    readonly Button preview=new(){Content="Show plan"};
    readonly Button apply=new(){Content="Approve and execute",IsEnabled=false};
    readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,AcceptsReturn=true};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    readonly Grid layout=new(){Height=60,Margin=new Thickness(0,8,0,8)};
    List<PartitionEntry> entries=new();
    MaintenancePlan? approved;
    PartitionEntry? selected;
    long bytes;
    string input="";
    bool busy,loaded;
    public PartitionMaintenanceWindow(){
        Title="RED RAM · Partition Maintenance";Width=1100;Height=680;MinWidth=820;MinHeight=560;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        if(Application.Current.TryFindResource("RedRamWindow") is Style style)Style=style;
        var root=new DockPanel{Margin=new Thickness(20)};Content=root;
        var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="Partition maintenance",FontSize=25,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="Preview a change first. Creating or splitting leaves the new partition unformatted. Merge is review-only; use Hide / restore letter for approved visibility changes.",TextWrapping=TextWrapping.Wrap});
        var row=new WrapPanel();
        Add(row,"Task",action);Add(row,"Disk / partition",target);Add(row,"Merge donor",donor);Add(row,"Size (GiB)",size);Add(row,"Adjust size",amountSlider);Add(row,"New label / letter",value);
        top.Children.Add(row);top.Children.Add(layout);
        var bar=new WrapPanel();bar.Children.Add(scan);bar.Children.Add(preview);bar.Children.Add(media);bar.Children.Add(queue);bar.Children.Add(visibility);bar.Children.Add(advancedReview);top.Children.Add(bar);top.Children.Add(status);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var bottom=new StackPanel{Margin=new Thickness(0,8,0,0)};bottom.Children.Add(backup);
        var confirm=new WrapPanel();confirm.Children.Add(new TextBlock{Text="Type confirmation shown in plan: ",VerticalAlignment=VerticalAlignment.Center});confirm.Children.Add(typed);confirm.Children.Add(apply);bottom.Children.Add(confirm);DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);root.Children.Add(report);
        advancedReview.Click+=(_,_)=>{Invalidate();new AdvancedPartitionReviewWindow{Owner=this}.ShowDialog();};visibility.Click+=(_,_)=>{Invalidate();new PartitionVisibilityWindow{Owner=this}.ShowDialog();};queue.Click+=(_,_)=>{Invalidate();new PartitionQueueWindow{Owner=this}.ShowDialog();};media.Click+=(_,_)=>{Invalidate();new MediaToolsWindow{Owner=this}.ShowDialog();};scan.Click+=async(_,_)=>await Scan();preview.Click+=(_,_)=>Preview();apply.Click+=async(_,_)=>await Apply();
        action.SelectionChanged+=(_,_)=>{Invalidate();Fields();};target.SelectionChanged+=(_,_)=>{Invalidate();Draw();};donor.SelectionChanged+=(_,_)=>Invalidate();size.TextChanged+=(_,_)=>Invalidate();value.TextChanged+=(_,_)=>Invalidate();
        amountSlider.ValueChanged+=(_,_)=>{if(loaded)size.Text=((int)amountSlider.Value).ToString(CultureInfo.InvariantCulture);};
        typed.TextChanged+=(_,_)=>Update();backup.Checked+=(_,_)=>Update();backup.Unchecked+=(_,_)=>Update();
        Loaded+=async(_,_)=>{loaded=true;await Scan();};Closing+=(_,e)=>{if(busy){e.Cancel=true;status.Text="Wait for the operation; do not interrupt a write.";}};
        Fields();
    }
    static void Add(WrapPanel row,string label,Control control){var col=new StackPanel{Margin=new Thickness(0,8,12,4)};col.Children.Add(new TextBlock{Text=label});col.Children.Add(control);row.Children.Add(col);}
    void Fields(){bool sizing=action.SelectedIndex is 0 or 1;size.IsEnabled=amountSlider.IsEnabled=!busy&&sizing;value.IsEnabled=!busy&&(action.SelectedIndex is 2 or 3);donor.IsEnabled=!busy&&action.SelectedIndex==5;}
    void Invalidate(){approved=null;typed.Text="";backup.IsChecked=false;Update();}
    void Update()=>apply.IsEnabled=!busy&&approved is {Allowed:true,Executable:true}&&typed.Text==approved.Confirmation&&backup.IsChecked==true&&PartitionWindowsService.IsAdmin()&&PartitionWindowsService.PowerBlock()==null&&PartitionWindowsService.PendingBlock()==null;
    void Busy(bool active){busy=active;foreach(var c in new Control[]{action,target,scan,preview,media,queue,visibility,advancedReview,typed,backup})c.IsEnabled=!active;Fields();Update();}
    async Task Scan(){
        if(busy)return;Invalidate();Busy(true);
        try{
            if(PartitionWorkflowStore.Load()!=null)throw new InvalidOperationException("Resume or archive the approved transfer first.");
            entries=await PartitionWindowsService.ScanAsync();
            target.ItemsSource=entries;donor.ItemsSource=entries.Where(x=>x.Letter.Length==1).ToList();
            target.SelectedItem=entries.FirstOrDefault(x=>x.Letter=="D")??entries.FirstOrDefault();
            status.Text="Disk scanned. Select a task and preview.";Draw();
        }catch(Exception ex){entries.Clear();target.ItemsSource=donor.ItemsSource=null;report.Text=ex.Message;}
        finally{Busy(false);}
    }
    void Draw(){
        layout.ColumnDefinitions.Clear();layout.Children.Clear();
        if(target.SelectedItem is not PartitionEntry p||p.DiskSize<=0)return;
        long cursor=0;int i=0;
        void AddBlock(long length,string label,Brush brush){
            if(length<=0)return;
            layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(length/(double)p.DiskSize,GridUnitType.Star)});
            var block=new Border{Background=brush,Margin=new Thickness(1),ToolTip=label,Child=new TextBlock{Text=label,Foreground=Brushes.White,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4)}};
            Grid.SetColumn(block,i++);layout.Children.Add(block);
        }
        foreach(var x in entries.Where(x=>x.DiskNumber==p.DiskNumber).OrderBy(x=>x.Offset)){
            if(x.Offset>cursor)AddBlock(x.Offset-cursor,"Unallocated",Brushes.DimGray);
            AddBlock(x.Size,$"{x.Letter} {x.Type} {x.Capacity}",x.PartitionId==p.PartitionId?Brushes.Firebrick:Brushes.SteelBlue);cursor=x.Offset+x.Size;
        }
        if(p.DiskSize>cursor)AddBlock(p.DiskSize-cursor,"Unallocated",Brushes.DimGray);
    }
    void Preview(){
        Invalidate();if(target.SelectedItem is not PartitionEntry p){report.Text="Select a disk or partition.";return;}
        selected=p;input=value.Text;bytes=0;
        if(action.SelectedIndex is 0 or 1){
            if(!int.TryParse(size.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int gb)||gb<1||gb>16384){report.Text="Enter 1–16384 GiB.";return;}
            bytes=gb*PartitionPlanner.GiB;
        }
        approved=PartitionMaintenance.Build((MaintenanceAction)action.SelectedIndex,p,entries,bytes,input,donor.SelectedItem as PartitionEntry);
        report.Text=approved.Message+(approved.Executable?"\n\nType "+approved.Confirmation+" and confirm backup to approve.":"");
        status.Text=approved.Allowed?"Plan ready.":"Operation blocked.";Update();
    }
    async Task Apply(){
        if(busy||approved is not {Allowed:true,Executable:true} plan||selected==null||!apply.IsEnabled)return;
        if(MessageBox.Show(this,plan.Message+"\n\nExecute this exact approved operation?","Confirm partition maintenance",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Busy(true);status.Text="Executing and verifying approved native operation. Do not shut down.";
        try{if(PartitionWorkflowStore.Load()!=null)throw new InvalidOperationException("An approved offline workflow exists.");await PartitionWindowsService.MaintainAsync(selected,entries,plan,bytes,input);report.Text="Native operation completed; geometry and requested result verified. A completed journal was retained.";status.Text="Complete. Rescan.";}
        catch(Exception ex){report.Text="Stopped: "+ex.Message;status.Text="No automatic retry; inspect layout and journal.";}
        finally{Invalidate();entries.Clear();target.ItemsSource=donor.ItemsSource=null;Draw();Busy(false);}
    }
}
