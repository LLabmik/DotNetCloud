using System.Runtime.CompilerServices;
using System.Text.Json;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Server.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DotNetCloud.Core.Server.Tests.Controllers;

/// <summary>
/// Guards the generic admin settings API against writing the write-only SMTP password row:
/// <c>PUT</c>/<c>DELETE /api/v1/core/admin/settings/dotnetcloud.core/AdminEmail:Password</c> must
/// return 400 <c>SETTING_FIXED</c>.
/// </summary>
[TestClass]
public sealed class AdminControllerFixedSettingTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static AdminController CreateController()
    {
        // The fixed-setting guard returns before any injected dependency is touched.
        var controller = (AdminController)RuntimeHelpers.GetUninitializedObject(typeof(AdminController));
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controller;
    }

    [TestMethod]
    public async Task UpsertSettingAsync_AdminEmailPassword_Returns400SettingFixed()
    {
        var controller = CreateController();

        var result = await controller.UpsertSettingAsync(
            SystemSettingKeys.CoreModule,
            SystemSettingKeys.AdminEmailPassword,
            new UpsertSystemSettingDto { Value = "plaintext", IsSensitive = true });

        var bad = result as BadRequestObjectResult;
        Assert.IsNotNull(bad);
        var json = JsonSerializer.Serialize(bad!.Value, JsonOptions);
        using var document = JsonDocument.Parse(json);
        Assert.AreEqual("SETTING_FIXED", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [TestMethod]
    public async Task DeleteSettingAsync_AdminEmailPassword_Returns400SettingFixed()
    {
        var controller = CreateController();

        var result = await controller.DeleteSettingAsync(
            SystemSettingKeys.CoreModule,
            SystemSettingKeys.AdminEmailPassword);

        var bad = result as BadRequestObjectResult;
        Assert.IsNotNull(bad);
        var json = JsonSerializer.Serialize(bad!.Value, JsonOptions);
        using var document = JsonDocument.Parse(json);
        Assert.AreEqual("SETTING_FIXED", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }
}
