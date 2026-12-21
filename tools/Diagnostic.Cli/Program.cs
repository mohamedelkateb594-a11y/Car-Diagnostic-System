using Diagnostic.Cli;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

return await CliRunner.RunAsync(args, Console.Out, stop.Token);
