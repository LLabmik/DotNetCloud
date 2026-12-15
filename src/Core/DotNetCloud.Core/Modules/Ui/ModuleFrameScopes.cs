namespace DotNetCloud.Core.Modules.Ui;

/// <summary>
/// Scopes a sandboxed module frame ticket can carry into its core-asserted module operation.
/// </summary>
public static class ModuleFrameScopes
{
    /// <summary>Normal interactive module UI scope.</summary>
    public const string Ui = "ui";

    /// <summary>Read-only embedded viewer scope.</summary>
    public const string Read = "read";
}
