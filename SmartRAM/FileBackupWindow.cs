using System.IO;
using System.Windows;
using System.Windows.Controls;
namespace SmartRAM;
public sealed class FileBackupWindow:Window
{
    readonly ComboBox mode=new(){ItemsSource=new[]{"Back up a folder","Verify archive","Restore to new folder"},SelectedIndex=0};
    readonly TextBox source=new(){MinWidth=350},destination=new(){MinWidth=350};
    readonly Button chooseSource=new(){Content="Choose source folder"},chooseDest=new(){Content="Choose destination parent"},preview=new(){Content="Review plan"},execute=new(){Content="Approve and run",IsEnabled=false},cancel=new(){Content="Cancel",IsEnabled=false};
    readonly TextBox report=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    CancellationTokenSource? cts;RecoveryDestination? approved;string from="",to="";int action=-1;bool busy;
    public FileBackupWindow(){
        Title="RED RAM · Verified file backup";Width=850;Height=560;MinWidth=650;MinHeight=470;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        if(Application.Current.TryFindResource("RedRamWindow") is Style style)Style=style;
        var root=new DockPanel{Margin=new Thickness(20)};Content=root;var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="Backup, verify and restore files",FontSize=24,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="Copies ordinary file contents and empty folders. Not a Windows/system image; does not preserve ACLs, alternate data streams, timestamps, hard links or other metadata. No snapshot of live applications. Only new destinations on an independently identified physical disk.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)});
        top.Children.Add(mode);var first=new WrapPanel();first.Children.Add(chooseSource);first.Children.Add(source);top.Children.Add(first);var second=new WrapPanel();second.Children.Add(chooseDest);second.Children.Add(destination);top.Children.Add(second);
        var row=new WrapPanel();row.Children.Add(preview);row.Children.Add(execute);row.Children.Add(cancel);top.Children.Add(row);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);root.Children.Add(report);
        chooseSource.Click+=(_,_)=>Pick(source);chooseDest.Click+=(_,_)=>{var d=new Microsoft.Win32.OpenFolderDialog{Title="Select destination parent"};if(d.ShowDialog()==true)destination.Text=Path.Combine(d.FolderName,(mode.SelectedIndex==2?"REDRAM-Restored-":"REDRAM-Backup-")+Guid.NewGuid().ToString("N")[..10]);};
        mode.SelectionChanged+=(_,_)=>{Invalidate();Fields();};source.TextChanged+=(_,_)=>Invalidate();destination.TextChanged+=(_,_)=>Invalidate();
        preview.Click+=(_,_)=>Review();execute.Click+=async(_,_)=>await Execute();cancel.Click+=(_,_)=>cts?.Cancel();Closing+=(_,e)=>{if(busy)e.Cancel=true;};Fields();
    }
    static void Pick(TextBox target){var d=new Microsoft.Win32.OpenFolderDialog{Title="Select source folder"};if(d.ShowDialog()==true)target.Text=d.FolderName;}
    void Fields(){destination.IsEnabled=chooseDest.IsEnabled=!busy&&mode.SelectedIndex!=1;}
    void Invalidate(){approved=null;action=-1;execute.IsEnabled=false;}
    void Busy(bool value){busy=value;foreach(var c in new Control[]{mode,source,chooseSource,preview})c.IsEnabled=!value;Fields();execute.IsEnabled=false;cancel.IsEnabled=value;}
    void Review(){
        Invalidate();try{
            from=FileBackupArchive.SafePath(source.Text);if(!Directory.Exists(from))throw new IOException("Source folder not found.");
            action=mode.SelectedIndex;
            if(action==1){report.Text="Read the archive manifest and rehash each file. No writes.\n"+from;execute.IsEnabled=true;return;}
            to=FileBackupArchive.SafePath(destination.Text);if(Directory.Exists(to)||File.Exists(to))throw new IOException("Choose a new destination folder.");
            approved=GuardedBackupService.Review(from,to);
            report.Text=(action==2?"Verify archive first, then restore into a NEW folder.":"Copy ordinary files into a NEW archive and verify each copied file.")+$"\nSource: {from} (disk {approved.Source.DiskNumber})\nDestination: {to} (disk {approved.Destination.DiskNumber})\nNo overwrite. A failed or cancelled task leaves incomplete output, never delete source files.";execute.IsEnabled=true;
        }catch(Exception ex){Invalidate();report.Text=ex.Message;}
    }
    async Task Execute(){
        if(busy||action<0||!execute.IsEnabled)return;
        int task=action;var reviewed=approved;string a=from,b=to;
        if(MessageBox.Show(this,report.Text,"Approve file operation",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Busy(true);cts=new();try{
            var progress=new Progress<string>(x=>report.Text=x);
            var result=await Task.Run(()=>task==1?FileBackupArchive.VerifyAsync(a,progress,cts.Token):GuardedBackupService.RunAsync(task==2,a,b,reviewed!,progress,cts.Token));
            report.Text=$"Completed and file hashes verified. {result.Files} file(s), {result.Bytes:N0} bytes.\n{result.Path}\nFile contents only; not a system recovery image.";
        }catch(Exception ex){report.Text="Stopped: "+ex.Message+"\nAny partial output must not be treated as a completed backup or restore.";}
        finally{cts.Dispose();cts=null;Invalidate();Busy(false);}
    }
}
