using DotNetCloud.UI.Shared.Security;
using Microsoft.AspNetCore.Components;

namespace DotNetCloud.UI.Web.Components.Pages.Auth;

/// <summary>Code-behind for the <see cref="ChangePassword"/> page.</summary>
public partial class ChangePassword : ComponentBase
{
    [SupplyParameterFromQuery]
    private string? ReturnUrl { get; set; }

    [SupplyParameterFromQuery]
    private string? Error { get; set; }

    [SupplyParameterFromQuery(Name = "changed")]
    private bool Changed { get; set; }

    private string SafeReturnUrl => LocalReturnUrl.Get(ReturnUrl);
}
