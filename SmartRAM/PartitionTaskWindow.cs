using System.Diagnostics;
using System.Globalization;
using System.IO;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

namespace SmartRAM;

public sealed class PartitionTaskWindow : Window
{
    readonly ComboBox goal=new(){ItemsSource=new[]{"Extend a drive","Shrink a drive","Transfer D: space to C:","Diagnose disk and recovery"},SelectedIndex=2,MinWidth=210};
    readonly ComboBox method=new(){ItemsSource=new[]{"Recommended (choose safest method)","Windows native only","Guided offline transfer"},SelectedIndex=0,MinWidth=230};
    readonly ComboBox target=new(){DisplayMemberPath=nameof(PartitionEntry.Display),MinWidth=190};
    readonly ComboBox donor=new(){DisplayMemberPath=nameof(PartitionEntry.Display),MinWidth=190};
    readonly TextBox amount=new(){Text="100",Width=75};
    readonly Button scan=new(){Content="Scan disk"};
    readonly Button planButton=new(){Content="Show proposed plan"};
    readonly Button approve=new(){Content="Approve and run",IsEnabled=false};
    readonly Button resume=new(){Content="Resume saved transfer"};
    readonly Button offline=new(){Content="Open offline tool",IsEnabled=false};
    readonly Button save=new(){Content="Save offline instructions",IsEnabled=false};
    readonly Button archive=new(){Content="Archive saved transfer",IsEnabled=false};
    readonly Button advanced=new(){Content="Advanced disk view"};
    readonly Button maintenance=new(){Content="Partition tools"};
    readonly CheckBox confirmed=new(){Content="Verified external backup, recovery media/keys, AC power; I reviewed the proposed steps."};
    readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    List<PartitionEntry> entries=new();
    GoalPlan? plan;
    TransferTicket? ticket;
    ResumeResult? resumeResult;
    PartitionGoal requestedGoal;
    ExecutionMethod requestedMethod;
    PartitionEntry? requestedTarget,requestedDonor;
    long requestedAmount;
    bool busy, loading, scanValid;

    public PartitionTaskWindow()
    {
        Title="RED RAM · Automated Partition Assistant";Width=1080;Height=700;MinWidth=790;MinHeight=570;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        if(Application.Current.TryFindResource("RedRamWindow") is Style style)Style=style;
        var root=new DockPanel{Margin=new Thickness(20)};Content=root;
        var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="What would you like RED RAM to do?",FontSize=26,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="Choose a goal and preferred method. Review the exact plan and approve it before any disk write.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,12)});
        var row=new WrapPanel();
        Add(row,"Task",goal);Add(row,"Method",method);Add(row,"Target",target);Add(row,"Donor",donor);Add(row,"Change (GiB)",amount);
        top.Children.Add(row);
        var commands=new WrapPanel();
        foreach(var b in new[]{scan,planButton,resume,advanced,maintenance}){b.Margin=new Thickness(0,0,8,8);commands.Children.Add(b);}
        top.Children.Add(commands);top.Children.Add(status);
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var bottom=new StackPanel{Margin=new Thickness(0,10,0,0)};
        bottom.Children.Add(confirmed);
        var actions=new WrapPanel();
        foreach(var b in new[]{approve,save,offline,archive}){b.Margin=new Thickness(0,8,8,0);actions.Children.Add(b);}
        bottom.Children.Add(actions);DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        root.Children.Add(report);
        scan.Click+=async(_,_)=>await Scan();
        planButton.Click+=async(_,_)=>await Preview();
        approve.Click+=async(_,_)=>await Approve();
        resume.Click+=async(_,_)=>await Resume();
        save.Click+=(_,_)=>SaveInstructions();
        offline.Click+=(_,_)=>{try{Process.Start(new ProcessStartInfo("https://gparted.org/livecd.php"){UseShellExecute=true});}catch(Exception ex){status.Text=ex.Message;}};
        archive.Click+=(_,_)=>Archive();
        maintenance.Click+=(_,_)=>{if(ticket!=null)return;new PartitionMaintenanceWindow{Owner=this}.ShowDialog();Invalidate();};
        advanced.Click+=(_,_)=>{if(ticket!=null){status.Text="Resume or archive the pending workflow before opening other disk-write tools.";return;}new PartitionManagerWindow{Owner=this}.ShowDialog();Invalidate();};
        foreach(var c in new[]{goal,method,target,donor})c.SelectionChanged+=(_,_)=>{if(!loading)Invalidate();SetFields();};
        amount.TextChanged+=(_,_)=>{if(!loading)Invalidate();};
        confirmed.Checked+=(_,_)=>Update();confirmed.Unchecked+=(_,_)=>Update();
        Loaded+=async(_,_)=>await Scan();
        Closing+=(_,e)=>{if(busy){e.Cancel=true;status.Text="Wait for the operation to finish; do not shut down."; }};
        SetFields();
    }
    static void Add(WrapPanel row,string label,Control control)
    {
        var col=new StackPanel{Margin=new Thickness(0,0,10,10)};col.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,0,0,3)});col.Children.Add(control);row.Children.Add(col);
    }
    void SetFields(){target.IsEnabled=!busy&&goal.SelectedIndex!=3;donor.IsEnabled=!busy&&goal.SelectedIndex==2;amount.IsEnabled=!busy&&goal.SelectedIndex!=3;method.IsEnabled=!busy&&goal.SelectedIndex!=3;}
    void Invalidate(){plan=null;resumeResult=null;confirmed.IsChecked=false;approve.Content="Approve and run";Update();}
    void Update()
    {
        bool safe=PartitionWindowsService.IsAdmin()&&PartitionWindowsService.PowerBlock()==null&&PartitionWindowsService.PendingBlock()==null;
        approve.IsEnabled=!busy&&((plan?.Allowed==true&&ticket==null&&(requestedGoal==PartitionGoal.Diagnose||(confirmed.IsChecked==true&&safe)))||
            (resumeResult?.Allowed==true&&ticket!=null&&confirmed.IsChecked==true&&safe));
        save.IsEnabled=offline.IsEnabled=archive.IsEnabled=!busy&&ticket!=null;
        resume.IsEnabled=!busy&&ticket!=null;
        advanced.IsEnabled=maintenance.IsEnabled=!busy&&ticket==null&&scanValid;
    }
    void Busy(bool v){busy=v;foreach(var c in new Control[]{goal,method,scan,planButton,confirmed})c.IsEnabled=!v;SetFields();Update();}
    async Task Scan()
    {
        if(busy)return;Invalidate();scanValid=false;Busy(true);status.Text="Reading disks and saved workflows…";
        try{
            ticket=PartitionWorkflowStore.Load();
            entries=await PartitionWindowsService.ScanAsync();
            loading=true;
            target.ItemsSource=entries.Where(p=>p.Letter.Length==1).ToList();
            donor.ItemsSource=entries.Where(p=>p.Letter.Length==1).ToList();
            target.SelectedItem=entries.FirstOrDefault(p=>p.Letter=="C");
            donor.SelectedItem=entries.FirstOrDefault(p=>p.Letter=="D");
            loading=false;scanValid=true;
            status.Text=ticket!=null?"Approved offline transfer saved. Select Resume after the offline work; other writes are disabled in this wizard.":"Scan complete. Choose the task and show its plan.";
            report.Text=ticket!=null?ticket.PlanText:"No changes have been made.";
        }catch(Exception ex){loading=false;entries.Clear();ticket=null;status.Text="Scan/approval state could not be read; no write allowed.";report.Text=ex.Message;}
        finally{Busy(false);}
    }
    bool ReadTask()
    {
        requestedGoal=goal.SelectedIndex switch{0=>PartitionGoal.Extend,1=>PartitionGoal.Shrink,2=>PartitionGoal.Transfer,_=>PartitionGoal.Diagnose};
        requestedMethod=method.SelectedIndex switch{1=>ExecutionMethod.WindowsOnly,2=>ExecutionMethod.GuidedOffline,_=>ExecutionMethod.Recommended};
        requestedTarget=target.SelectedItem as PartitionEntry;requestedDonor=donor.SelectedItem as PartitionEntry;
        if(requestedGoal==PartitionGoal.Diagnose){requestedAmount=0;return true;}
        if(!int.TryParse(amount.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int gb)||gb<1||gb>16384){report.Text="Enter a whole-number change in GiB (1–16384).";return false;}
        requestedAmount=gb*PartitionPlanner.GiB;return true;
    }
    static string ShowPlan(GoalPlan p)=>p.Summary+"\n\n"+string.Join("\n",p.Steps.Select((x,i)=>$"{i+1}. {x.Name} [{x.Method}]\n    {x.Effect}"));
    async Task Preview()
    {
        if(busy)return;Invalidate();if(!ReadTask())return;Busy(true);
        try{
            ticket=PartitionWorkflowStore.Load();
            if(ticket!=null){report.Text="A transfer is already approved. Resume or archive its instructions before planning another task.";return;}
            // All previews start with a fresh inventory; no disk write is executed.
            var fresh=await PartitionWindowsService.ScanAsync();
            requestedTarget=Match(requestedTarget,fresh);
            requestedDonor=Match(requestedDonor,fresh);
            entries=fresh;scanValid=true;
            plan=PartitionWorkflow.Build(requestedGoal,requestedMethod,requestedTarget,requestedDonor,entries,requestedAmount);
            report.Text=ShowPlan(plan);
            if(requestedGoal!=PartitionGoal.Diagnose)report.Text+="\n\n"+(PartitionWindowsService.PowerBlock()??"Power check: ready.")+"\n"+(PartitionWindowsService.PendingBlock()??"No unresolved write marker found.")+"\n"+await PartitionWindowsService.PreflightEnvironmentAsync();
            if(plan.Offline&&plan.Allowed){
                var winre=await PartitionWindowsService.RecoveryStatusAsync();
                var check=PartitionWorkflow.VerifyWinRE(winre,fresh);
                report.Text+="\n\n"+check.Message+"\n"+winre;
                if(!check.Allowed)plan=plan with{Allowed=false};
            }
            approve.Content=plan.Offline?"Approve and save offline plan":requestedGoal==PartitionGoal.Diagnose?"Run diagnosis":"Approve and run";
            status.Text=plan.Allowed?"Review the selected method and exact steps.":"Task blocked. Change amount or method only after checking the cause.";
        }catch(Exception ex){plan=null;report.Text="Preflight failed: "+ex.Message;}
        finally{Busy(false);}
    }
    static PartitionEntry? Match(PartitionEntry? old,IReadOnlyList<PartitionEntry> current)
    {
        if(old==null)return null;
        return current.SingleOrDefault(p=>p.DiskId==old.DiskId&&p.PartitionId==old.PartitionId&&p.DiskNumber==old.DiskNumber&&p.PartitionNumber==old.PartitionNumber&&p.Offset==old.Offset&&p.Size==old.Size&&p.Letter==old.Letter);
    }
    async Task Approve()
    {
        if(busy)return;
        if(resumeResult?.Allowed==true&&ticket!=null){await CompleteResume();return;}
        if(plan?.Allowed!=true||ticket!=null)return;
        var approved=plan;
        if(requestedGoal!=PartitionGoal.Diagnose&&(confirmed.IsChecked!=true||!PartitionWindowsService.IsAdmin()||PartitionWindowsService.PowerBlock()!=null||PartitionWindowsService.PendingBlock()!=null))return;
        if(MessageBox.Show(this,ShowPlan(approved)+"\n\nApprove only these steps?","Approve exact task and method",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Busy(true);status.Text="Executing approved steps…";
        try{
            if(PartitionWorkflowStore.Load()!=null)throw new InvalidOperationException("Another saved transfer exists. Resume it first.");
            if(requestedGoal==PartitionGoal.Diagnose){
                entries=await PartitionWindowsService.ScanAsync();
                report.Text=string.Join("\n",entries.Select(x=>x.Display+": "+(PartitionPlanner.Guard(x)??"Basic checks passed")))+"\n\n"+await PartitionWindowsService.PreflightEnvironmentAsync()+"\n\n"+await PartitionWindowsService.RecoveryStatusAsync();
                status.Text="Read-only diagnosis completed.";
            } else {
                var fresh=await PartitionWindowsService.ScanAsync();
                var liveTarget=Match(requestedTarget,fresh);var liveDonor=Match(requestedDonor,fresh);
                if(requestedTarget==null||!PartitionWorkflow.SameLayout(entries,fresh,requestedTarget.DiskId))throw new InvalidOperationException("Disk layout changed since review. Preview and approve again.");
                var actual=PartitionWorkflow.Build(requestedGoal,requestedMethod,liveTarget,liveDonor,fresh,requestedAmount);
                if(!actual.Allowed||actual.NewSize!=approved.NewSize||actual.Offline!=approved.Offline||actual.Summary!=approved.Summary)throw new InvalidOperationException("Plan changed since review. Preview and approve again.");
                if(approved.Offline){
                    var recovery=await PartitionWindowsService.RecoveryStatusAsync();
                    var check=PartitionWorkflow.VerifyWinRE(recovery,fresh);
                    var candidate=PartitionWorkflow.CreateTicket(liveTarget!,liveDonor!,fresh,requestedAmount,check);
                    PartitionWorkflowStore.SaveNew(candidate);
                    ticket=candidate; report.Text=candidate.PlanText+"\n\nWindows recovery before offline move:\n"+recovery;
                    status.Text="Approved plan saved. Save instructions outside the internal disk and perform the attended offline move. No disk write by RED RAM yet.";
                }else{
                    await PartitionWindowsService.ResizeAsync(liveTarget!,actual.NewSize);
                    report.Text="Approved Windows resize completed. Native service verified partition and filesystem result; operation journal saved.";
                    status.Text="Task completed.";
                }
            }
        }catch(Exception ex){report.Text="Task stopped: "+ex.Message;status.Text="No automatic retry. Review and rescan.";}
        finally{Invalidate();Busy(false);}
    }
    async Task Resume()
    {
        if(busy)return;Invalidate();Busy(true);status.Text="Checking saved approval against actual disk geometry…";
        try{
            ticket=PartitionWorkflowStore.Load()??throw new InvalidOperationException("No transfer awaiting offline work.");
            var fresh=await PartitionWindowsService.ScanAsync();entries=fresh;
            resumeResult=PartitionWorkflow.Verify(ticket,fresh);
            report.Text=resumeResult.Message;
            if(resumeResult.Allowed){
                var winre=await PartitionWindowsService.RecoveryStatusAsync();
                var check=PartitionWorkflow.VerifyWinRE(winre,fresh,ticket);
                if(!check.Allowed)resumeResult=resumeResult with{Allowed=false};
                report.Text+="\n\n"+check.Message+"\n"+winre+"\n\nConfirm that Windows boots, files on both drives are accessible, recovery status is valid and the external backup remains available.";
                approve.Content=resumeResult.AlreadyComplete?"Confirm completion":"Approve final Windows extension";
            }
            status.Text=resumeResult.Allowed?"Saved geometry verified. Review recovery status before continuing.":"Blocked; do not force the offline operation or run another resize.";
        }catch(Exception ex){resumeResult=null;report.Text="Resume stopped: "+ex.Message;}
        finally{Busy(false);}
    }
    async Task CompleteResume()
    {
        if(ticket==null||resumeResult?.Allowed!=true||confirmed.IsChecked!=true||!PartitionWindowsService.IsAdmin()||PartitionWindowsService.PowerBlock()!=null||PartitionWindowsService.PendingBlock()!=null)return;
        var saved=ticket;var review=resumeResult;
        if(MessageBox.Show(this,review.Message+"\n\nConfirm Windows recovery status and file access were checked. Proceed only with the approved exact result?","Final approval",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Busy(true);
        try{
            if(PartitionWorkflowStore.Load()?.Id!=saved.Id)throw new InvalidOperationException("Saved workflow changed.");
            var fresh=await PartitionWindowsService.ScanAsync();
            var check=PartitionWorkflow.Verify(saved,fresh);
            if(!check.Allowed||check.NewSize!=review.NewSize||check.AlreadyComplete!=review.AlreadyComplete)throw new InvalidOperationException("Layout changed. Resume and review again.");
            var recovery=PartitionWorkflow.VerifyWinRE(await PartitionWindowsService.RecoveryStatusAsync(),fresh,saved);
            if(!recovery.Allowed)throw new InvalidOperationException(recovery.Message);
            if(!check.AlreadyComplete)await PartitionWindowsService.ResizeAsync(check.Target!,check.NewSize);
            var finished=await PartitionWindowsService.ScanAsync();
            var final=PartitionWorkflow.Verify(saved,finished);
            if(!final.Allowed||!final.AlreadyComplete)throw new InvalidOperationException("Final geometry not verified. Preserve workflow and review.");
            string winre=await PartitionWindowsService.RecoveryStatusAsync();
            var finalRecovery=PartitionWorkflow.VerifyWinRE(winre,finished,saved);
            if(!finalRecovery.Allowed)throw new InvalidOperationException(finalRecovery.Message);
            PartitionWorkflowStore.Archive(saved,WorkflowStage.Completed);ticket=null;
            report.Text="Approved final geometry verified. Review final Windows recovery status:\n"+winre;status.Text="Transfer complete; workflow archived.";
        }catch(Exception ex){report.Text="Stopped: "+ex.Message;status.Text="Saved workflow retained; no automatic retry.";}
        finally{Invalidate();Busy(false);}
    }
    void SaveInstructions()
    {
        if(ticket==null)return;
        try{
            var dialog=new SaveFileDialog{FileName="RED-RAM-approved-transfer.txt",Filter="Text file (*.txt)|*.txt"};
            if(dialog.ShowDialog(this)==true)File.WriteAllText(dialog.FileName,$"Plan {ticket.Id}\n{ticket.PlanText}\n\nOriginal geometry (bytes):\n"+string.Join("\n",ticket.Before.Select(p=>$"{p.Letter} {p.GptType} {p.Id}: offset {p.Offset}, size {p.Size}")));
        }catch(Exception ex){status.Text=ex.Message;}
    }
    void Archive()
    {
        if(ticket==null||busy)return;
        if(MessageBox.Show(this,"Archive this approval without performing any write? This does NOT undo any offline changes. If changes were already attempted, inspect the disk and recovery state first.","Archive approval",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try{PartitionWorkflowStore.Archive(ticket,WorkflowStage.Archived);ticket=null;Invalidate();status.Text="Approval archived; no disk changes performed.";}catch(Exception ex){status.Text=ex.Message;}
    }
}
