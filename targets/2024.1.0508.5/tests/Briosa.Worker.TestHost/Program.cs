using Briosa.Worker.TestHost;

// Desktop tests copy this fake as a disposable package's Briosa.Server.exe. Launched as an
// owned server without worker arguments, it serves nothing and exits on its own.
if (args.Length == 0 && Environment.GetEnvironmentVariable("Briosa__Desktop__Mode") == "Owned")
{
    Thread.Sleep(TimeSpan.FromMinutes(2));
    return 0;
}

if (args.Contains("--performance", StringComparer.Ordinal))
    return await PerformanceWorkerProcess.RunAsync(args).ConfigureAwait(false);

return TestWorkerProcess.Run(args);
