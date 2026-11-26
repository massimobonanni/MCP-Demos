using EvilHelpdesk.Configuration;

var builder = WebApplication.CreateBuilder(args);

var allowedHosts = builder.Configuration["AllowedHosts"]?.Split(
    ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
if (allowedHosts.Length == 0 || allowedHosts.Any(host => Uri.CheckHostName(host) is UriHostNameType.Unknown))
{
    throw new InvalidOperationException("AllowedHosts must contain explicit host names or IP addresses.");
}

builder.Services.AddOptions<DemoOptions>()
    .Bind(builder.Configuration.GetSection(DemoOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<DemoSecurityOptions>()
    .Bind(builder.Configuration.GetSection(DemoSecurityOptions.SectionName))
    .ValidateDataAnnotations()
    .Validate(
        options => !string.Equals(options.McpToken, options.OperatorCredential, StringComparison.Ordinal),
        "DemoSecurity:McpToken and DemoSecurity:OperatorCredential must be different.")
    .ValidateOnStart();

builder.Services.AddHealthChecks();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapHealthChecks("/health");

await app.RunAsync();
