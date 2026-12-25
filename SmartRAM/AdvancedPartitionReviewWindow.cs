using System.Windows;
using System.Windows.Controls;
namespace SmartRAM;
public sealed class AdvancedPartitionReviewWindow:Window
{
    readonly ComboBox action=new(){ItemsSource=new[]{"Merge two data partitions","Filesystem conversion","GPT / MBR conversion","4K / MiB realignment"},SelectedIndex=0};
    readonly ComboBox source=new(){DisplayMemberPath=nameof(PartitionEntry.Display),MinWidth=240},donor=new(){DisplayMemberPath=nameof(PartitionEntry.Display),MinWidth=240};
    readonly Button scan=new(){Content="Scan"},review=new(){Content="Review"};
    readonly TextBox report=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    List<PartitionEntry> entries=new();
    public AdvancedPartitionReviewWindow(){
        Title="RED RAM · Advanced partition review";Width=840;Height=500;MinWidth=650;MinHeight=380;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        if(Application.Current.TryFindResource("RedRamWindow") is Style style)Style=style;
        var root=new DockPanel{Margin=new Thickness(20)};Content=root;
        var top=new StackPanel();top.Children.Add(new TextBlock{Text="Advanced partition review",FontSize=24,FontWeight=FontWeights.SemiBold});top.Children.Add(new TextBlock{Text="Read-only planning for operations that still require verified offline or restoration testing. This screen never writes a partition.",TextWrapping=TextWrapping.Wrap});
        var row=new WrapPanel();foreach(var c in new Control[]{action,source,donor,scan,review}){c.Margin=new Thickness(0,5,8,5);row.Children.Add(c);}top.Children.Add(row);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);root.Children.Add(report);
        action.SelectionChanged+=(_,_)=>{donor.IsEnabled=action.SelectedIndex==0;report.Text="Review changed selection.";};source.SelectionChanged+=(_,_)=>report.Text="Review changed selection.";donor.SelectionChanged+=(_,_)=>report.Text="Review changed selection.";
        scan.Click+=async(_,_)=>await Scan();review.Click+=(_,_)=>Review();Loaded+=async(_,_)=>await Scan();
    }
    async Task Scan(){scan.IsEnabled=review.IsEnabled=false;try{entries=await PartitionWindowsService.ScanAsync();source.ItemsSource=entries;donor.ItemsSource=entries;source.SelectedIndex=entries.Count>0?0:-1;donor.SelectedIndex=entries.Count>1?1:-1;report.Text="Choose task and review.";}catch(Exception ex){report.Text=ex.Message;}finally{scan.IsEnabled=review.IsEnabled=true;}}
    void Review(){var p=source.SelectedItem as PartitionEntry;report.Text=action.SelectedIndex switch{0=>AdvancedPartitionReview.Merge(p,donor.SelectedItem as PartitionEntry,entries),1=>AdvancedPartitionReview.FileSystem(p),2=>AdvancedPartitionReview.DiskStyle(p),_=>AdvancedPartitionReview.Alignment(p,entries)};}
}
