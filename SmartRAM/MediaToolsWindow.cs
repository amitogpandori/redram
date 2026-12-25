using System.Windows;
using System.Windows.Controls;
namespace SmartRAM;

public sealed class MediaToolsWindow:Window
{
    readonly ComboBox volumes=new(){DisplayMemberPath=nameof(PartitionEntry.Display),MinWidth=250};
    readonly ComboBox fs=new(){ItemsSource=new[]{"exFAT","NTFS","FAT32"},SelectedIndex=0,MinWidth=100};
    readonly TextBox label=new(){Text="MEDIA",Width=100},typed=new(){Width=150};
    readonly CheckBox backup=new(){Content="I have independently verified my backup and understand this erases all files."};
    readonly TextBox output=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly Button scan=new(){Content="Scan USB"},preview=new(){Content="Preview format"},apply=new(){Content="Approve quick format",IsEnabled=false},health=new(){Content="Disk health report"},files=new(){Content="Backup / restore files"},images=new(){Content="Disk images / migration"};
    List<PartitionEntry> entries=new();MediaFormatPlan? approved;PartitionEntry? selected;bool busy;
    public MediaToolsWindow(){
        Title="RED RAM · Media and disk health";Width=880;Height=610;MinWidth=660;MinHeight=490;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        if(Application.Current.TryFindResource("RedRamWindow") is Style style)Style=style;
        var root=new DockPanel{Margin=new Thickness(20)};Content=root;var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="Media formatting and disk health",FontSize=25,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text=MediaFormatPlanner.Compatibility,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)});
        var row=new WrapPanel();foreach(var c in new Control[]{volumes,fs,label,scan,preview,health,files,images}){c.Margin=new Thickness(0,4,8,4);row.Children.Add(c);}top.Children.Add(row);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var bottom=new StackPanel();bottom.Children.Add(backup);var confirm=new WrapPanel();confirm.Children.Add(new TextBlock{Text="Type confirmation from plan: ",VerticalAlignment=VerticalAlignment.Center});confirm.Children.Add(typed);confirm.Children.Add(apply);bottom.Children.Add(confirm);DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);root.Children.Add(output);
        scan.Click+=async(_,_)=>await Scan();health.Click+=async(_,_)=>await Health();preview.Click+=(_,_)=>Preview();apply.Click+=async(_,_)=>await Apply();images.Click+=(_,_)=>{Invalidate();new DiskImageWindow{Owner=this}.ShowDialog();};files.Click+=(_,_)=>{Invalidate();new FileBackupWindow{Owner=this}.ShowDialog();};
        volumes.SelectionChanged+=(_,_)=>Invalidate();fs.SelectionChanged+=(_,_)=>Invalidate();label.TextChanged+=(_,_)=>Invalidate();typed.TextChanged+=(_,_)=>Update();backup.Checked+=(_,_)=>Update();backup.Unchecked+=(_,_)=>Update();
        Loaded+=async(_,_)=>await Scan();Closing+=(_,e)=>{if(busy)e.Cancel=true;};
    }
    void Invalidate(){approved=null;typed.Text="";backup.IsChecked=false;Update();}
    void Update()=>apply.IsEnabled=!busy&&approved is {Allowed:true}&&typed.Text==approved.Confirmation&&backup.IsChecked==true&&PartitionWindowsService.IsAdmin()&&PartitionWindowsService.PowerBlock()==null&&PartitionWindowsService.PendingBlock()==null;
    void Busy(bool b){busy=b;foreach(var c in new Control[]{volumes,fs,label,typed,backup,scan,preview,health,files,images})c.IsEnabled=!b;Update();}
    async Task Scan(){
        if(busy)return;Invalidate();Busy(true);
        try{entries=await PartitionWindowsService.ScanAsync();volumes.ItemsSource=entries.Where(x=>x.Bus=="USB"&&x.Letter.Length==1).ToList();volumes.SelectedIndex=volumes.Items.Count>0?0:-1;output.Text=volumes.Items.Count==0?"No lettered USB device found. Internal drives are excluded.":"Select a USB volume, filesystem and label, then preview. No changes have been made.";}
        catch(Exception ex){entries.Clear();volumes.ItemsSource=null;output.Text=ex.Message;}finally{Busy(false);}
    }
    async Task Health(){
        if(busy)return;Invalidate();Busy(true);try{output.Text=await PartitionWindowsService.DiskHealthAsync();}catch(Exception e){output.Text=e.Message;}finally{Busy(false);}
    }
    void Preview(){
        Invalidate();selected=volumes.SelectedItem as PartitionEntry;
        approved=MediaFormatPlanner.Build(selected,entries,(string)fs.SelectedItem,label.Text);
        output.Text=approved.Message+(approved.Allowed?"\n\nType "+approved.Confirmation+" to approve.":"");Update();
    }
    async Task Apply(){
        if(busy||approved is not {Allowed:true} plan||selected==null||!apply.IsEnabled)return;
        if(MessageBox.Show(this,plan.Message,"Erase this exact USB volume?",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Busy(true);output.Text="Formatting the approved USB. Do not unplug or shut down.";
        try{if(PartitionWorkflowStore.Load()!=null)throw new InvalidOperationException("Resolve pending offline transfer before formatting.");await PartitionWindowsService.FormatMediaAsync(selected,plan);output.Text="Quick format completed and filesystem, label and geometry checked. Safely eject the USB before connecting to the TV.";}
        catch(Exception ex){output.Text="Stopped: "+ex.Message+"\nNo automatic retry.";}
        finally{Invalidate();entries.Clear();volumes.ItemsSource=null;Busy(false);}
    }
}
