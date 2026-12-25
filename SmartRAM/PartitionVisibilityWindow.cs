using System.Windows;
using System.Windows.Controls;
namespace SmartRAM;
public sealed class PartitionVisibilityWindow:Window
{
    readonly ComboBox visible=new(){DisplayMemberPath=nameof(PartitionEntry.Display),MinWidth=230},hidden=new(){DisplayMemberPath=nameof(VisibilityTicket.Display),MinWidth=230};
    readonly Button scan=new(){Content="Scan"},hide=new(){Content="Review remove letter"},show=new(){Content="Review restore letter"},apply=new(){Content="Approve",IsEnabled=false};
    readonly TextBox typed=new(){Width=150},report=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly CheckBox backup=new(){Content="Verified external backup and closed applications using this drive."};
    List<PartitionEntry> entries=new();VisibilityTicket? plan;bool restore,busy;
    public PartitionVisibilityWindow(){
        Title="RED RAM · Drive visibility";Width=790;Height=470;MinWidth=620;MinHeight=410;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        if(Application.Current.TryFindResource("RedRamWindow") is Style style)Style=style;
        var root=new DockPanel{Margin=new Thickness(20)};Content=root;var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="Hide and restore drive letter",FontSize=24,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="Removes the ordinary drive letter only. This is not encryption or access control. RED RAM retains a receipt to restore the original letter by disk and partition identity.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,7,0,7)});
        var row=new WrapPanel();foreach(var c in new Control[]{visible,hide,hidden,show,scan}){c.Margin=new Thickness(0,4,6,4);row.Children.Add(c);}top.Children.Add(row);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var bottom=new StackPanel();bottom.Children.Add(backup);var bar=new WrapPanel();bar.Children.Add(new TextBlock{Text="Type confirmation: "});bar.Children.Add(typed);bar.Children.Add(apply);bottom.Children.Add(bar);DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);root.Children.Add(report);
        scan.Click+=async(_,_)=>await Scan();hide.Click+=(_,_)=>Review(false);show.Click+=(_,_)=>Review(true);apply.Click+=async(_,_)=>await Apply();
        visible.SelectionChanged+=(_,_)=>Invalidate();hidden.SelectionChanged+=(_,_)=>Invalidate();typed.TextChanged+=(_,_)=>Update();backup.Checked+=(_,_)=>Update();backup.Unchecked+=(_,_)=>Update();Loaded+=async(_,_)=>await Scan();Closing+=(_,e)=>{if(busy)e.Cancel=true;};
    }
    string Confirmation=>plan==null?"":(restore?"RESTORE ":"HIDE ")+plan.Expected.Letter+":";
    void Invalidate(){plan=null;typed.Text="";backup.IsChecked=false;Update();}
    void Update()=>apply.IsEnabled=!busy&&plan!=null&&typed.Text==Confirmation&&backup.IsChecked==true&&PartitionWindowsService.IsAdmin()&&PartitionWindowsService.PowerBlock()==null&&PartitionWindowsService.PendingBlock()==null;
    void Busy(bool b){busy=b;foreach(var c in new Control[]{visible,hidden,scan,hide,show,typed,backup})c.IsEnabled=!b;Update();}
    async Task Scan(){
        if(busy)return;Invalidate();Busy(true);try{
            entries=await PartitionWindowsService.ScanAsync();visible.ItemsSource=entries.Where(x=>VisibilityPlanner.Block(x,entries)==null).ToList();hidden.ItemsSource=PartitionWindowsService.VisibilityTickets();visible.SelectedIndex=visible.Items.Count>0?0:-1;hidden.SelectedIndex=hidden.Items.Count>0?0:-1;report.Text="Select a visible drive or an original receipt.";
        }catch(Exception e){report.Text=e.Message;}finally{Busy(false);}
    }
    void Review(bool r){
        Invalidate();restore=r;
        if(r){if(hidden.SelectedItem is not VisibilityTicket t||!VisibilityPlanner.CanRestore(t,entries)){report.Text="Original disk or drive letter is unavailable.";return;}plan=t;}
        else{if(visible.SelectedItem is not PartitionEntry p||VisibilityPlanner.Block(p,entries)!=null){report.Text="Choose eligible data volume.";return;}plan=new(p,entries.Where(x=>x.DiskId==p.DiskId).ToArray());}
        report.Text=(r?"Restore original drive letter: ":"Remove ordinary drive letter: ")+plan.Display+"\nNo formatting or partition movement. Affected applications can lose access.\nType "+Confirmation+" to approve.";Update();
    }
    async Task Apply(){
        if(busy||plan==null||!apply.IsEnabled)return;
        if(MessageBox.Show(this,report.Text,"Approve visibility change",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Busy(true);try{if(PartitionWorkflowStore.Load()!=null)throw new InvalidOperationException("Resolve offline transfer first.");await PartitionWindowsService.ChangeVisibilityAsync(plan,restore);report.Text="Visibility operation verified. Rescan to refresh receipts.";}
        catch(Exception e){report.Text="Stopped: "+e.Message+"\nNo automatic retry.";}finally{Invalidate();visible.ItemsSource=hidden.ItemsSource=null;Busy(false);}
    }
}
