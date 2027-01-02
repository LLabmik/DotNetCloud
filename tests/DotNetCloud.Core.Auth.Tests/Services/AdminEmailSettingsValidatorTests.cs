using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.DTOs;

namespace DotNetCloud.Core.Auth.Tests.Services;

/// <summary>
/// Tests for <see cref="AdminEmailSettingsValidator"/>.
/// </summary>
[TestClass]
public class AdminEmailSettingsValidatorTests
{
    private static AdminEmailSettingsUpdateDto Valid() => new()
    {
        Enabled = true,
        Host = "smtp.example.com",
        Port = 587,
        Security = "StartTls",
        Username = "mailer",
        FromAddress = "cloud@example.com",
        FromName = "DotNetCloud",
        ExtraRecipients = "help@example.com",
    };

    [TestMethod]
    public void Validate_ValidSettings_ReturnsNull()
    {
        Assert.IsNull(AdminEmailSettingsValidator.Validate(Valid()));
    }

    [TestMethod]
    [DataRow("StartTls")]
    [DataRow("SslOnConnect")]
    public void Validate_SecurityWithUsername_IsAccepted(string security)
    {
        var dto = Valid();
        dto.Security = security;

        Assert.IsNull(AdminEmailSettingsValidator.Validate(dto));
    }

    [TestMethod]
    public void Validate_SecurityNoneWithUsername_IsRejected()
    {
        var dto = Valid();
        dto.Security = "None";

        var error = AdminEmailSettingsValidator.Validate(dto);

        Assert.IsNotNull(error);
        StringAssert.Contains(error, "None");
    }

    [TestMethod]
    public void Validate_SecurityNoneWithoutUsername_IsAccepted()
    {
        var dto = Valid();
        dto.Security = "None";
        dto.Username = string.Empty;

        Assert.IsNull(AdminEmailSettingsValidator.Validate(dto));
    }

    [TestMethod]
    [DataRow("smtp.example.com\r\nBcc: evil@example.com")]
    [DataRow("smtp example.com")]
    [DataRow("smtps://smtp.example.com")]
    public void Validate_HostWithControlCharsWhitespaceOrScheme_IsRejected(string host)
    {
        var dto = Valid();
        dto.Host = host;

        Assert.IsNotNull(AdminEmailSettingsValidator.Validate(dto));
    }

    [TestMethod]
    public void Validate_EnabledWithoutHostOrFromAddress_IsRejected()
    {
        var noHost = Valid();
        noHost.Host = string.Empty;
        Assert.IsNotNull(AdminEmailSettingsValidator.Validate(noHost));

        var noFrom = Valid();
        noFrom.FromAddress = string.Empty;
        Assert.IsNotNull(AdminEmailSettingsValidator.Validate(noFrom));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(65536)]
    public void Validate_PortOutOfRange_IsRejected(int port)
    {
        var dto = Valid();
        dto.Port = port;

        Assert.IsNotNull(AdminEmailSettingsValidator.Validate(dto));
    }

    [TestMethod]
    public void Validate_InvalidFromAddress_IsRejected()
    {
        var dto = Valid();
        dto.FromAddress = "not-an-address";

        Assert.IsNotNull(AdminEmailSettingsValidator.Validate(dto));
    }

    [TestMethod]
    public void Validate_FromNameWithCrLf_IsRejected()
    {
        var dto = Valid();
        dto.FromName = "DotNetCloud\r\nBcc: evil@example.com";

        Assert.IsNotNull(AdminEmailSettingsValidator.Validate(dto));
    }

    [TestMethod]
    public void Validate_RelativeBaseUrl_IsRejected()
    {
        var dto = Valid();
        dto.BaseUrl = "/admin";

        Assert.IsNotNull(AdminEmailSettingsValidator.Validate(dto));
    }

    [TestMethod]
    public void Validate_InvalidExtraRecipient_IsRejected()
    {
        var dto = Valid();
        dto.ExtraRecipients = "good@example.com, not-an-address";

        Assert.IsNotNull(AdminEmailSettingsValidator.Validate(dto));
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(100001)]
    public void Validate_DailyRelayLimitOutOfRange_IsRejected(int limit)
    {
        var dto = Valid();
        dto.DailyRelayLimit = limit;

        var error = AdminEmailSettingsValidator.Validate(dto);

        Assert.IsNotNull(error);
        StringAssert.Contains(error, "daily relay limit");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(500)]
    [DataRow(100000)]
    public void Validate_DailyRelayLimitInRange_IsAccepted(int limit)
    {
        var dto = Valid();
        dto.DailyRelayLimit = limit;

        Assert.IsNull(AdminEmailSettingsValidator.Validate(dto));
    }

    [TestMethod]
    public void NormalizeSecurity_MapsCaseInsensitively_AndDefaultsBlank()
    {
        Assert.AreEqual("StartTls", AdminEmailSettingsValidator.NormalizeSecurity("starttls"));
        Assert.AreEqual("SslOnConnect", AdminEmailSettingsValidator.NormalizeSecurity("SSLONCONNECT"));
        Assert.AreEqual("StartTls", AdminEmailSettingsValidator.NormalizeSecurity(" "));
        Assert.IsNull(AdminEmailSettingsValidator.NormalizeSecurity("bogus"));
    }

    [TestMethod]
    public void NormalizeExtraRecipients_TrimsAndJoins()
    {
        Assert.AreEqual(
            "a@example.com, b@example.com",
            AdminEmailSettingsValidator.NormalizeExtraRecipients(" a@example.com ;  b@example.com ,"));
    }
}
