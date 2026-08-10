var builder = WebApplication.CreateBuilder(args);

// "WebRoot" points at the *published* CryptoManager.Net.UI output's wwwroot folder (not this project's
// own) - passed in via --WebRoot=<path> at launch, so this host never needs rebuilding when the UI changes,
// only the UI itself needs republishing.
var webRoot = builder.Configuration["WebRoot"]
    ?? throw new InvalidOperationException("Missing required --WebRoot=<path to published UI's wwwroot> argument.");
builder.Environment.WebRootPath = webRoot;

var app = builder.Build();

app.UseBlazorFrameworkFiles();
app.UseStaticFiles();
app.UseRouting();
app.MapFallbackToFile("index.html");

app.Run();
