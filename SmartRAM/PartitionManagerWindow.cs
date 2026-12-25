using System.Diagnostics;
using System.Globalization;
using System.IO;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace SmartRAM;

public sealed class PartitionManagerWindow : Window
{
    readonly DataGrid grid = new() { AutoGenerateColumns=false, IsReadOnly=true, SelectionMode=DataGridSelectionMode.Single, MinHeight=190 };
    readonly ComboBox donor = new() { DisplayMemberPath=nameof(PartitionEntry.Display), MinWidth=220 };
    readonly TextBox amount = new() { Text="100", Width=75 };
    readonly TextBox report = new() { IsReadOnly=true, TextWrapping=TextWrapping.Wrap, AcceptsReturn=true, VerticalScrollBarVisibility=ScrollBarVisibility.Auto, MinHeight=150 };
    readonly CheckBox backup = new() { Content="I have a verified external backup, recovery media/keys, and AC power." };
    readonly Button refresh = new() { Content="Scan disks" };
    readonly Button extend = new() { Content="Preview extend" };
    readonly Button shrink = new() { Content="Preview shrink" };
    readonly Button transfer = new() { Content="Plan D: → C: transfer" };
    readonly Button apply = new() { Content="Apply native resize", IsEnabled=false };
    readonly Button blockers = new() { Content="Check blockers" };
    readonly Button winre = new() { Content="Check Windows recovery" };
    readonly Button gparted = new() { Content="Open free offline tool" };
    readonly Button copy = new() { Content="Copy plan" };
    readonly Button export = new() { Content="Save plan…" };
    readonly TextBlock status = new() { TextWrapping=TextWrapping.Wrap };
    List<PartitionEntry> partitions = new();
    (PartitionEntry Entry, PartitionPlan Plan)? pending;
    bool busy;

    public PartitionManagerWindow()
    {
        Title="RED RAM · Partition Manager"; Width=1140; Height=740; MinWidth=850; MinHeight=620;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        if (Application.Current.TryFindResource("RedRamWindow") is Style style) Style=style;
        var root = new DockPanel { Margin=new Thickness(20) };
        Content=root;
        var header=new StackPanel();
        header.Children.Add(new TextBlock { Text="Partition Manager", FontSize=27, FontWeight=FontWeights.SemiBold });
        header.Children.Add(new TextBlock { Text="Inspect layout, preview native NTFS resizing, and prepare offline transfers. No source drive formatting or deletion.", TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,6,0,12) });
        var bar = new WrapPanel();
        foreach(var control in new Control[]{refresh,blockers,winre,gparted,copy,export}) { control.Margin=new Thickness(0,0,8,8); bar.Children.Add(control); }
        header.Children.Add(bar);
        header.Children.Add(status);
        DockPanel.SetDock(header,Dock.Top); root.Children.Add(header);
        var body=new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height=new GridLength(1,GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height=new GridLength(1,GridUnitType.Star) });
        foreach (var (label,property,width) in new (string,string,double)[]{
            ("Disk",nameof(PartitionEntry.DiskNumber),45),("Part",nameof(PartitionEntry.PartitionNumber),45),
            ("Drive",nameof(PartitionEntry.Letter),60),("Type",nameof(PartitionEntry.Type),110),
            ("Size",nameof(PartitionEntry.Capacity),100),("Free",nameof(PartitionEntry.FreeSpace),100),
            ("FS",nameof(PartitionEntry.FileSystem),70),("Health",nameof(PartitionEntry.Health),80),
            ("Encryption",nameof(PartitionEntry.Encryption),150),("Filesystem state",nameof(PartitionEntry.DirtyState),105),("Offset (bytes)",nameof(PartitionEntry.Offset),130)})
            grid.Columns.Add(new DataGridTextColumn { Header=label,Binding=new Binding(property),Width=new DataGridLength(width) });
        grid.Margin=new Thickness(0,8,0,8); body.Children.Add(grid);
        var controls=new StackPanel { Margin=new Thickness(0,4,0,10) };
        var line=new WrapPanel();
        line.Children.Add(new TextBlock { Text="Selected partition = target. Change (GiB):", VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,4) });
        foreach(var c in new Control[]{amount,extend,shrink}) { c.Margin=new Thickness(0,0,8,4);line.Children.Add(c); }
        line.Children.Add(new TextBlock { Text="Donor:",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,4) });
        foreach(var c in new Control[]{donor,transfer}) { c.Margin=new Thickness(0,0,8,4);line.Children.Add(c); }
        controls.Children.Add(line);
        var confirm=new WrapPanel(); backup.Margin=new Thickness(0,4,12,4); confirm.Children.Add(backup); confirm.Children.Add(apply); controls.Children.Add(confirm);
        Grid.SetRow(controls,1); body.Children.Add(controls);
        Grid.SetRow(report,2); body.Children.Add(report); root.Children.Add(body);

        refresh.Click+=async (_,_)=>await Scan();
        blockers.Click+=async (_,_)=>await CheckBlockers();
        winre.Click+=async (_,_)=>await Recovery();
        extend.Click+=(_,_)=>Preview(false);
        shrink.Click+=(_,_)=>Preview(true);
        transfer.Click+=(_,_)=>PreviewTransfer();
        apply.Click+=async (_,_)=>await Apply();
        gparted.Click+=(_,_)=>{try{Process.Start(new ProcessStartInfo("https://gparted.org/livecd.php"){UseShellExecute=true});}catch(Exception ex){status.Text=ex.Message;}};
        copy.Click+=(_,_)=>{try{if(report.Text.Length>0)Clipboard.SetText(report.Text);}catch(Exception ex){status.Text=ex.Message;}};
        grid.SelectionChanged+=(_,_)=>Invalidate();
        donor.SelectionChanged+=(_,_)=>Invalidate();
        amount.TextChanged+=(_,_)=>Invalidate();
        backup.Checked+=(_,_)=>UpdateApply();
        backup.Unchecked+=(_,_)=>UpdateApply();
        export.Click+=(_,_)=>{
            try {
                var dialog=new SaveFileDialog { FileName="RED-RAM-partition-plan.txt", Filter="Text files (*.txt)|*.txt" };
                if(dialog.ShowDialog(this)==true) File.WriteAllText(dialog.FileName, "RED RAM partition snapshot — "+DateTime.Now.ToString("O")+"\n"+
                    string.Join("\n",partitions.Select(p=>$"{p.Display} | {p.DiskModel} ({p.DiskSize/PartitionPlanner.GiB} GiB) | Offset {p.Offset} | Type {p.Type} | Encryption {p.Encryption}"))+"\n\n"+report.Text);
            }catch(Exception ex){status.Text=ex.Message;}
        };
        Loaded+=async (_,_)=>await Scan();
        Closing+=(_,e)=>{if(busy){e.Cancel=true;status.Text="Wait for the Windows operation to finish. Do not power off."; }};
    }

    void Invalidate() { pending=null; backup.IsChecked=false; UpdateApply(); }
    void UpdateApply() => apply.IsEnabled=!busy && pending.HasValue && backup.IsChecked==true && PartitionWindowsService.IsAdmin() && PartitionWindowsService.PowerBlock()==null && PartitionWindowsService.PendingBlock()==null;
    void Busy(bool value)
    {
        busy=value;
        foreach(var c in new Control[]{grid,donor,amount,refresh,extend,shrink,transfer,blockers,winre,backup,gparted,copy,export}) c.IsEnabled=!value;
        UpdateApply();
    }
    async Task Scan()
    {
        if(busy)return; Invalidate(); Busy(true);
        grid.ItemsSource=null; donor.ItemsSource=null; partitions.Clear();
        status.Text="Reading disk layout and Windows resize bounds…";
        try
        {
            partitions=(await PartitionWindowsService.ScanAsync()).OrderBy(p=>p.DiskNumber).ThenBy(p=>p.Offset).ToList();
            grid.ItemsSource=partitions;
            donor.ItemsSource=partitions.Where(p=>p.Letter.Length==1).ToList();
            grid.SelectedItem=partitions.FirstOrDefault(p=>p.Letter=="C");
            donor.SelectedItem=partitions.FirstOrDefault(p=>p.Letter=="D");
            status.Text=PartitionWindowsService.IsAdmin() ? "Scan complete. Select a target and preview." : "Read-only mode. Close and start RED RAM as administrator for full checks and native resize.";
            report.Text="The offline planner never changes disk data. Save the plan to separate media before rebooting. For native resizing, back up first and confirm the exact change.";
        }
        catch(Exception ex){status.Text="Scan failed; changes blocked.";report.Text=ex.Message;}
        finally{Busy(false);}
    }
    long? Amount()
    {
        if(!int.TryParse(amount.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var gb)||gb<1||gb>16384)
        {report.Text="Enter a whole number from 1 to 16384 GiB.";return null;}
        return gb*PartitionPlanner.GiB;
    }
    void Preview(bool reduce)
    {
        Invalidate(); if(grid.SelectedItem is not PartitionEntry p){report.Text="Select a target partition.";return;}
        var bytes=Amount(); if(bytes is null)return;
        var plan=PartitionPlanner.Resize(p,reduce?-bytes.Value:bytes.Value);
        report.Text=plan.Message;
        if(plan.Allowed){pending=(p,plan);var blocker=PartitionWindowsService.PowerBlock()??PartitionWindowsService.PendingBlock();if(blocker!=null)report.Text+="\nBLOCK: "+blocker;UpdateApply();}
    }
    void PreviewTransfer()
    {
        Invalidate();
        if(grid.SelectedItem is not PartitionEntry target || donor.SelectedItem is not PartitionEntry source){report.Text="Select a target and donor.";return;}
        var bytes=Amount();if(bytes is null)return;
        report.Text=PartitionPlanner.Transfer(target,source,partitions,bytes.Value).Message;
    }
    async Task CheckBlockers()
    {
        if(busy)return; Invalidate();
        var target=grid.SelectedItem as PartitionEntry;
        var source=donor.SelectedItem as PartitionEntry;
        Busy(true);
        try
        {
            var lines=new List<string>{
                "RED RAM · Preflight (read-only)",
                PartitionWindowsService.IsAdmin()?"Administrator: yes":"BLOCK: restart RED RAM as administrator.",
                PartitionWindowsService.PowerBlock()??"AC/battery: ready.",
                PartitionWindowsService.PendingBlock()??"Prior write marker: not found.",
                await PartitionWindowsService.PreflightEnvironmentAsync(),
                ""
            };
            foreach(var p in new[]{target,source}.OfType<PartitionEntry>().Distinct())
            {
                lines.Add(p.Display);
                lines.Add(PartitionPlanner.Guard(p)??"Basic disk, encryption, filesystem and health checks passed.");
                lines.Add(p.Min>0 && p.Max>=p.Size ? $"Windows size range: {p.Min/(double)PartitionPlanner.GiB:F2}–{p.Max/(double)PartitionPlanner.GiB:F2} GiB; current {p.Capacity}." : "BLOCK: native resize bounds unavailable.");
            }
            if(target!=null && source!=null && Amount() is long bytes)
                lines.Add(PartitionPlanner.Transfer(target,source,partitions,bytes).Message);
            lines.Add("Offline checks still required: boot media, Secure Boot compatibility, visibility of the internal disk, full shutdown, backup and WinRE verification. Do not switch controller mode or force a protected operation.");
            report.Text=string.Join("\n",lines);
        }
        catch(Exception ex){report.Text="Preflight incomplete; do not proceed. "+ex.Message;}
        finally{Busy(false);}
    }
    async Task Recovery()
    {
        if(busy)return;Invalidate();Busy(true);
        try{report.Text=await PartitionWindowsService.RecoveryStatusAsync();}
        catch(Exception ex){report.Text=ex.Message;}
        finally{Busy(false);}
    }
    async Task Apply()
    {
        if(busy||pending is not { } operation||backup.IsChecked!=true||!PartitionWindowsService.IsAdmin())return;
        var blocker=PartitionWindowsService.PowerBlock()??PartitionWindowsService.PendingBlock();if(blocker!=null){report.Text=blocker;UpdateApply();return;}
        if(MessageBox.Show(this,operation.Plan.Message+"\n\nThis is a disk write. Backup must be verified; keep AC power connected. Do not interrupt. Continue?","Confirm exact native resize",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Invalidate();Busy(true);status.Text="Windows is resizing the partition. Do not shut down.";
        bool ok=false;
        try{await PartitionWindowsService.ResizeAsync(operation.Entry,operation.Plan.NewSize);ok=true;report.Text="Native resize completed and verified by Windows. Rescan to review. The operation journal is in LocalAppData/RED RAM/PartitionHistory.";}
        catch(Exception ex){report.Text="Operation stopped or verification failed. Do not retry blindly; inspect the layout and recovery status.\n"+ex.Message;}
        finally{Busy(false); status.Text=ok?"Completed. Rescan before further changes.":"Stopped. Rescan and inspect before any change."; grid.ItemsSource=null;donor.ItemsSource=null;partitions.Clear();}
    }
}
