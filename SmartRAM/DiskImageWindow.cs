using System.IO;
using System.Windows;
using System.Windows.Controls;
namespace SmartRAM;
public sealed class DiskImageWindow:Window
{
    readonly ComboBox mode=new(){ItemsSource=new[]{"Whole physical disk → image file","Verify existing recovery image","SSD / disk migration review","Restore image to new VHD"},SelectedIndex=0};
    readonly ComboBox source=new(){DisplayMemberPath=nameof(PartitionEntry.Display),MinWidth=250},target=new(){DisplayMemberPath=nameof(PartitionEntry.Display),MinWidth=250};
    readonly TextBox filename=new(){MinWidth=360},restoreFile=new(){MinWidth=300};
    readonly Button pickRestore=new(){Content="Choose new VHD"};
    readonly Button scan=new(){Content="Scan disks"},pick=new(){Content="Choose image file"},review=new(){Content="Review plan"},run=new(){Content="Approve and run",IsEnabled=false},cancel=new(){Content="Cancel",IsEnabled=false};
    readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    List<PartitionEntry> entries=new();DiskImageReview? plan;RecoveryDestination? restoreApproval;string verifyPath="";bool busy;CancellationTokenSource? cts;
    public DiskImageWindow(){
        Title="RED RAM · Disk images and migration";Width=890;Height=590;MinWidth=650;MinHeight=470;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        if(Application.Current.TryFindResource("RedRamWindow") is Style style)Style=style;
        var root=new DockPanel{Margin=new Thickness(20)};Content=root;var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="Disk images and migration",FontWeight=FontWeights.SemiBold,FontSize=24});
        top.Children.Add(new TextBlock{Text="Whole-disk imaging reads every sector of a direct disk into a new file on separate hardware. Live disk files may be inconsistent; not a bootable backup. Physical restore and cloning to another drive are not enabled.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)});
        top.Children.Add(mode);var controls=new WrapPanel();foreach(var c in new Control[]{source,target,scan,filename,pick,restoreFile,pickRestore,review,run,cancel}){c.Margin=new Thickness(0,4,8,4);controls.Children.Add(c);}top.Children.Add(controls);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);root.Children.Add(report);
        scan.Click+=async(_,_)=>await Scan();pick.Click+=(_,_)=>Pick();review.Click+=(_,_)=>Review();run.Click+=async(_,_)=>await Run();cancel.Click+=(_,_)=>cts?.Cancel();
        mode.SelectionChanged+=(_,_)=>{Invalidate();Fields();};source.SelectionChanged+=(_,_)=>Invalidate();target.SelectionChanged+=(_,_)=>Invalidate();filename.TextChanged+=(_,_)=>Invalidate();restoreFile.TextChanged+=(_,_)=>Invalidate();pickRestore.Click+=(_,_)=>{var d=new Microsoft.Win32.SaveFileDialog{Title="New fixed VHD file",FileName="REDRAM-Restored-"+Guid.NewGuid().ToString("N")[..8]+".vhd",Filter="Fixed VHD (*.vhd)|*.vhd"};if(d.ShowDialog()==true)restoreFile.Text=d.FileName;};
        Loaded+=async(_,_)=>await Scan();Closing+=(_,e)=>{if(busy)e.Cancel=true;};Fields();
    }
    void Invalidate(){plan=null;restoreApproval=null;verifyPath="";run.IsEnabled=false;}
    void Fields(){source.IsEnabled=!busy&&(mode.SelectedIndex is 0 or 2);target.IsEnabled=!busy&&mode.SelectedIndex==2;filename.IsEnabled=pick.IsEnabled=!busy&&mode.SelectedIndex!=2;restoreFile.Visibility=pickRestore.Visibility=mode.SelectedIndex==3?Visibility.Visible:Visibility.Collapsed;restoreFile.IsEnabled=pickRestore.IsEnabled=!busy;}
    void Busy(bool b){busy=b;foreach(var c in new Control[]{mode,scan,review})c.IsEnabled=!b;run.IsEnabled=false;cancel.IsEnabled=b;Fields();}
    async Task Scan(){
        if(busy)return;Invalidate();Busy(true);cancel.IsEnabled=false;try{
            entries=await PartitionWindowsService.ScanAsync();var anchors=entries.Where(x=>x.Letter.Length==1).GroupBy(x=>x.DiskNumber).Select(x=>x.First()).ToList();
            source.ItemsSource=anchors;target.ItemsSource=anchors;source.SelectedIndex=anchors.Count>0?0:-1;target.SelectedIndex=anchors.Count>1?1:-1;
            report.Text="Select mode and source. For whole-disk images choose a new file on a separate direct hardware disk.";
        }catch(Exception ex){report.Text=ex.Message;}finally{Busy(false);}
    }
    void Pick(){
        if(mode.SelectedIndex==0){var d=new Microsoft.Win32.SaveFileDialog{Title="New whole-disk image",FileName="REDRAM-Disk-"+Guid.NewGuid().ToString("N")[..8]+".img",Filter="Raw disk image (*.img)|*.img"};if(d.ShowDialog()==true)filename.Text=d.FileName;}
        else if(mode.SelectedIndex is 1 or 3){var d=new Microsoft.Win32.OpenFileDialog{Title="Select recovery image",Filter="Raw disk image (*.img)|*.img|All files (*.*)|*.*"};if(d.ShowDialog()==true)filename.Text=d.FileName;}
    }
    void Review(){
        Invalidate();try{
            if(mode.SelectedIndex==2){report.Text=DiskImageVerification.MigrationReview(source.SelectedItem as PartitionEntry,target.SelectedItem as PartitionEntry,entries);return;}
            if(mode.SelectedIndex==3){verifyPath=FileBackupArchive.SafePath(filename.Text);if(!File.Exists(verifyPath)||!File.Exists(verifyPath+".manifest.json"))throw new IOException("Completed whole-disk image required.");restoreApproval=GuardedBackupService.Review(verifyPath,restoreFile.Text);if(File.Exists(restoreApproval.Path)||File.Exists(restoreApproval.Path+".partial"))throw new IOException("Choose a new VHD filename.");report.Text="Verify the raw whole-disk image, then restore its sector payload into NEW fixed VHD: "+restoreApproval.Path+"\nNo physical drive write or automatic mount. Only recorded 512-byte logical-sector images; not a bootability guarantee.";run.IsEnabled=true;return;}
            if(mode.SelectedIndex==1){verifyPath=FileBackupArchive.SafePath(filename.Text);if(!File.Exists(verifyPath)||!File.Exists(verifyPath+".manifest.json"))throw new IOException("Image and completed manifest required.");report.Text="Read-only independent SHA-256 verification of "+verifyPath+" against its manifest. No disk writes.";run.IsEnabled=true;return;}
            if(source.SelectedItem is not PartitionEntry p)throw new InvalidOperationException("Select source disk.");
            plan=PhysicalDiskImageService.Review(p,entries,filename.Text);
            report.Text=$"Read every sector of disk {p.DiskNumber} · {p.DiskModel} · {p.DiskSize/(double)PartitionPlanner.GiB:F2} GiB.\nNew image: {plan.Placement.Path} (physical disk {plan.Placement.Destination.DiskNumber}).\nSource is opened read-only; no physical clone or format. Close applications to reduce inconsistency. Full file readback required; no resume/overwrite. Live Windows image is not a verified bootable backup.";
            run.IsEnabled=true;
        }catch(Exception ex){Invalidate();report.Text=ex.Message;}
    }
    async Task Run(){
        if(busy||!run.IsEnabled)return;var approved=plan;var restore=restoreApproval;string path=verifyPath;
        if(MessageBox.Show(this,report.Text,"Approve image operation",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Busy(true);cts=new();try{
            var progress=new Progress<string>(x=>report.Text=x);
            void GuardRestore(){if(restore==null||GuardedBackupService.Review(path,restore.Path)!=restore)throw new IOException("Image/destination physical mapping changed.");}
            var result=await Task.Run(()=>approved!=null?PhysicalDiskImageService.CreateAsync(approved,progress,cts.Token):restore!=null?FixedVhdRestore.RestoreAsync(path,restore.Path,GuardRestore,progress,cts.Token):DiskImageVerification.VerifyAsync(path,progress,cts.Token));
            report.Text=$"{result.Kind} · {result.Bytes:N0} bytes\nSHA-256: {result.Sha256}\n{result.Message}";
        }catch(Exception ex){report.Text="Stopped: "+ex.Message+"\nIncomplete output must not be treated as a verified backup.";}
        finally{cts.Dispose();cts=null;Invalidate();Busy(false);}
    }
}
