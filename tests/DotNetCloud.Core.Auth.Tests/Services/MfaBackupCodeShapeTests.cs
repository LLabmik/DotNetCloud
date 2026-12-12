using DotNetCloud.Core.Auth.Services;

namespace DotNetCloud.Core.Auth.Tests.Services;

[TestClass]
public class MfaBackupCodeShapeTests
{
    [TestMethod]
    public void LooksLikeBackupCode_WithSixDigitTotp_ReturnsFalse()
    {
        // The point of the check: a wrong TOTP must not run ten PBKDF2 verifications.
        Assert.IsFalse(MfaService.LooksLikeBackupCode("000000"));
        Assert.IsFalse(MfaService.LooksLikeBackupCode("123456"));
    }

    [TestMethod]
    public void LooksLikeBackupCode_WithGeneratedCode_ReturnsTrue()
    {
        Assert.IsTrue(MfaService.LooksLikeBackupCode("ABCDEFGHJK"));
        Assert.IsTrue(MfaService.LooksLikeBackupCode("23456789AB"));
    }

    [TestMethod]
    public void LooksLikeBackupCode_WithSeparators_AcceptsTheNormalizedForm()
    {
        Assert.IsTrue(MfaService.LooksLikeBackupCode("abcde-fghjk"));
        Assert.IsTrue(MfaService.LooksLikeBackupCode("abcdef ghjk"));
    }

    [TestMethod]
    public void LooksLikeBackupCode_WithEmptyOrWrongLength_ReturnsFalse()
    {
        Assert.IsFalse(MfaService.LooksLikeBackupCode(null));
        Assert.IsFalse(MfaService.LooksLikeBackupCode(""));
        Assert.IsFalse(MfaService.LooksLikeBackupCode("ABCD"));
        Assert.IsFalse(MfaService.LooksLikeBackupCode("ABCDEFGHJKL"));
    }

    [TestMethod]
    public void LooksLikeBackupCode_WithAmbiguousLetters_ReturnsFalse()
    {
        // I, O, 0 and 1 are not in the generator alphabet.
        Assert.IsFalse(MfaService.LooksLikeBackupCode("ABCDEFGHIJ"));
        Assert.IsFalse(MfaService.LooksLikeBackupCode("ABCDEFGH0K"));
    }
}
