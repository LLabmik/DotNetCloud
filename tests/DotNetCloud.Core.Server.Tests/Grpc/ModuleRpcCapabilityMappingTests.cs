using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Grpc.Capabilities;
using DotNetCloud.Core.Grpc.ModuleApi.V1;
using Google.Protobuf.Reflection;

namespace DotNetCloud.Core.Server.Tests.Grpc;

/// <summary>
/// Every RPC on a module-facing service must have an explicit enforcement decision: a capability
/// mapping, or an entry on the self-service allow-list with a documented reason.
/// </summary>
/// <remarks>
/// The test reflects the generated descriptors, so adding an RPC to either proto without updating
/// <see cref="CapabilityCatalog"/> fails here instead of shipping an unenforced endpoint.
/// <c>LogAudit</c>, <c>SubmitSearchIndex</c> and <c>GetGroupsForUser</c> were previously unmapped
/// and therefore callable regardless of grants.
/// </remarks>
[TestClass]
public class ModuleRpcCapabilityMappingTests
{
    [TestMethod]
    public void EveryCoreCapabilitiesRpc_HasEnforcementDecision() =>
        AssertEveryRpcIsKnown(DotNetCloud.Core.Grpc.Capabilities.CoreCapabilities.Descriptor);

    [TestMethod]
    public void EveryModuleApiRpc_HasEnforcementDecision() =>
        AssertEveryRpcIsKnown(ModuleApi.Descriptor);

    [TestMethod]
    [DataRow("BroadcastRealtimeEvent", "IRealtimeBroadcaster")]
    [DataRow("LogAudit", "IAuditLogger")]
    [DataRow("SubmitSearchIndex", "ISearchProvider")]
    [DataRow("GetGroupsForUser", "ITeamDirectory")]
    [DataRow("CleanupAdminSharedFolder", "IAdminSharedFolderCleanup")]
    public void CoreCapabilities_PreviouslyUnenforcedOrRetieredRpc_MapsToExpectedCapability(
        string rpc,
        string expected)
    {
        var capability = CapabilityCatalog.ResolveCapability(
            CapabilityCatalog.Rpc(CapabilityCatalog.CoreCapabilitiesService, rpc));

        Assert.AreEqual(expected, capability);
    }

    [TestMethod]
    [DataRow("ReportHealth")]
    [DataRow("CheckUserConsent")]
    [DataRow("GetGrantedScopes")]
    [DataRow("RenewUserAssertion")]
    public void ModuleApi_SelfServiceRpc_IsAllowListedWithoutCapability(string rpc)
    {
        var path = CapabilityCatalog.Rpc(CapabilityCatalog.ModuleApiService, rpc);

        Assert.IsTrue(CapabilityCatalog.IsSelfServiceRpc(path), $"{rpc} should be self-service.");
        Assert.IsNull(CapabilityCatalog.ResolveCapability(path));
    }

    [TestMethod]
    [DataRow("ListFiles", nameof(IFileDirectory))]
    [DataRow("GetFileInfo", nameof(IFileDirectory))]
    [DataRow("DownloadFile", nameof(IFileDirectory))]
    [DataRow("ExtractFileText", nameof(IFileDirectory))]
    [DataRow("ExtractSheet", nameof(IFileDirectory))]
    [DataRow("SearchContent", nameof(IFileDirectory))]
    [DataRow("UploadFile", nameof(IFileWriter))]
    [DataRow("DeleteFile", nameof(IFileWriter))]
    [DataRow("CreateFolder", nameof(IFileWriter))]
    [DataRow("CreateModuleFileShare", nameof(IFileWriter))]
    [DataRow("DeleteModuleFileShares", nameof(IFileWriter))]
    public void ModuleApi_FilesRpc_MapsToTheFileCapability(string rpc, string expected)
    {
        var capability = CapabilityCatalog.ResolveCapability(
            CapabilityCatalog.Rpc(CapabilityCatalog.ModuleApiService, rpc));

        Assert.AreEqual(expected, capability);
        Assert.IsTrue(
            CapabilityCatalog.RequiresGrant(expected),
            "Reading or writing the user's real files must stay grant-gated.");
    }

    [TestMethod]
    public void ModuleApi_WriteRpc_IsNotSatisfiedByAReadOnlyGrant()
    {
        var read = CapabilityCatalog.ResolveCapability(
            CapabilityCatalog.Rpc(CapabilityCatalog.ModuleApiService, "ListFiles"));
        var write = CapabilityCatalog.ResolveCapability(
            CapabilityCatalog.Rpc(CapabilityCatalog.ModuleApiService, "UploadFile"));

        Assert.AreEqual(nameof(IFileDirectory), read);
        Assert.AreEqual(nameof(IFileWriter), write);
        Assert.AreNotEqual(read, write);
    }

    [TestMethod]
    [DataRow("GetMediaLibrarySources")]
    [DataRow("SetMediaLibrarySources")]
    [DataRow("ListMediaLibraryFolders")]
    [DataRow("GetMediaLibraryFolder")]
    [DataRow("StartMediaLibraryScan")]
    [DataRow("GetMediaLibraryScanStatus")]
    [DataRow("CancelMediaLibraryScan")]
    [DataRow("CountMediaLibraryItemsNotInSources")]
    [DataRow("PruneMediaLibraryItemsNotInSources")]
    public void ModuleApi_MediaLibraryRpc_MapsToRestrictedMediaLibraryCapability(string rpc)
    {
        var capability = CapabilityCatalog.ResolveCapability(
            CapabilityCatalog.Rpc(CapabilityCatalog.ModuleApiService, rpc));

        Assert.AreEqual(nameof(IMediaLibrary), capability);
        Assert.IsTrue(
            CapabilityCatalog.RequiresGrant(nameof(IMediaLibrary)),
            "The media library reads the user's file tree, so it must stay grant-gated.");
    }

    [TestMethod]
    [DataRow("CreateAnonymousShare")]
    [DataRow("RevokeAnonymousShare")]
    [DataRow("RotateAnonymousShare")]
    public void ModuleApi_AnonymousShareRpc_MapsToRestrictedShareLinksCapability(string rpc)
    {
        var capability = CapabilityCatalog.ResolveCapability(
            CapabilityCatalog.Rpc(CapabilityCatalog.ModuleApiService, rpc));

        Assert.AreEqual(nameof(IModuleShareLinks), capability);
        Assert.IsTrue(
            CapabilityCatalog.RequiresGrant(nameof(IModuleShareLinks)),
            "publishing a resource outside the authenticated UI requires an explicit grant.");
    }

    private static void AssertEveryRpcIsKnown(ServiceDescriptor service)
    {
        foreach (var method in service.Methods)
        {
            var path = CapabilityCatalog.Rpc(service.FullName, method.Name);

            Assert.IsTrue(
                CapabilityCatalog.IsKnownRpc(path),
                $"RPC '{path}' has no capability mapping and is not allow-listed, so it would be " +
                "denied at runtime (and was previously unenforced). Add it to CapabilityCatalog.");
        }
    }
}
