using ConsoleAppFramework;
using LocalReview.Cli;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var app = ConsoleApp.Create();
app.Add<Commands>();
await app.RunAsync(args);
