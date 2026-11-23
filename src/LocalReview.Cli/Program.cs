using ConsoleAppFramework;
using LocalReview.Cli;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var app = ConsoleApp.Create();
app.Add<Commands>();
app.Add<PullCommands>("pr");
await app.RunAsync(args);
