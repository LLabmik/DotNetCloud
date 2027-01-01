namespace DotNetCloud.Client.Core.VirtualFiles;

/// <summary>Creates platform-appropriate virtual file providers (one per sync context).</summary>
public interface IVirtualFileProviderFactory
{
    /// <summary>Gets whether the platform supports virtual (files-on-demand) sync.</summary>
    bool SupportsVirtualFiles { get; }

    /// <summary>Creates a new, uninitialised provider instance for a single sync context.</summary>
    IVirtualFileProvider Create();
}
