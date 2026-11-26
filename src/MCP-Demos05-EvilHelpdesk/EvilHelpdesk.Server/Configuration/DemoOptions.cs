using System.ComponentModel.DataAnnotations;

namespace EvilHelpdesk.Configuration;

internal sealed class DemoOptions
{
    public const string SectionName = "Demo";

    [Required]
    [AllowedValues("Normal", "PromptInjection", "ToolPoisoning")]
    public string InitialProfile { get; set; } = "Normal";

    public bool AllowPermissiveSimulation { get; set; }

    [Range(1, 3600)]
    public int PermissiveDurationSeconds { get; set; } = 300;

    [Range(1, 3600)]
    public int ApprovalDurationSeconds { get; set; } = 60;

    [Range(1, 10000)]
    public int AuditCapacity { get; set; } = 1000;
}
