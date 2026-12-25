using SmartRAM;
if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||args.Length!=2)throw new InvalidOperationException("Disposable runner only.");
var root=Path.GetFullPath(Environment.GetEnvironmentVariable("RUNNER_TEMP")!)+Path.DirectorySeparatorChar;
foreach(string p in args)if(!Path.GetFullPath(p).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Runner temp only.");
var r=await FixedVhdRestore.RestoreAsync(args[0],args[1],null,null,CancellationToken.None);
Console.WriteLine($"PASS restored fixed VHD payload {r.Bytes} bytes, SHA256 {r.Sha256}");
