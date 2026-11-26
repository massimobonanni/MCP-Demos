using System.ComponentModel.DataAnnotations;

namespace EvilHelpdesk.Configuration;

internal sealed class DemoSecurityOptions
{
    public const string SectionName = "DemoSecurity";

    [Required(ErrorMessage = "DemoSecurity:McpToken is required.")]
    public string McpToken { get; set; } = string.Empty;

    [Required(ErrorMessage = "DemoSecurity:OperatorCredential is required.")]
    public string OperatorCredential { get; set; } = string.Empty;
}
