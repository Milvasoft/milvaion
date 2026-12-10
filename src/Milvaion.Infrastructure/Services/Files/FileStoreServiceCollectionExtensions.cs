using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Files;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.Infrastructure.HealthChecks;

namespace Milvaion.Infrastructure.Services.Files;

/// <summary>
/// Registers the file store.
/// </summary>
public static class FileStoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IFileStore"/> for <c>FileStore:Provider</c> (Local, S3, AzureBlob; None turns files off), the
    /// file service, the URL signer, the health check and the retention service.
    /// </summary>
    public static IServiceCollection AddFileStore(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(FileStoreOptions.SectionKey);
        var options = section.Get<FileStoreOptions>() ?? new FileStoreOptions();

        services.AddOptions<FileStoreOptions>().Bind(section);

        services.AddSingleton(sp =>
        {
            var signer = new FileUrlSigner(sp.GetRequiredService<IOptions<FileStoreOptions>>().Value.SigningKey);

            if (signer.IsEphemeral && options.Enabled)
                sp.GetService<ILoggerFactory>()?.CreateLogger(typeof(FileStoreServiceCollectionExtensions))
                  .LogWarning("FileStore:SigningKey is not set: file URLs signed by the API work only on this instance until it restarts.");

            return signer;
        });

        services.AddScoped<IFileService, FileService>();

        if (!options.Enabled)
            return services;

        services.AddSingleton<IFileStore>(sp => Create(sp.GetRequiredService<IOptions<FileStoreOptions>>().Value, sp.GetService<IHostEnvironment>()));

        services.AddHealthChecks().AddCheck<FileStoreHealthCheck>("FileStore", tags: ["storage", "files"]);

        services.AddHostedService<FileRetentionService>();

        return services;
    }

    /// <summary>
    /// The store of a provider.
    /// </summary>
    public static IFileStore Create(FileStoreOptions options, IHostEnvironment environment = null)
    {
        var provider = (options.Provider ?? FileStoreProviders.Local).Trim();

        if (provider.Equals(FileStoreProviders.S3, StringComparison.OrdinalIgnoreCase))
            return new S3FileStore(options.S3);

        if (provider.Equals(FileStoreProviders.AzureBlob, StringComparison.OrdinalIgnoreCase))
            return new AzureBlobFileStore(options.AzureBlob);

        if (provider.Equals(FileStoreProviders.Local, StringComparison.OrdinalIgnoreCase))
        {
            var root = options.Local?.RootPath;

            if (string.IsNullOrWhiteSpace(root))
                root = new LocalFileStoreOptions().RootPath;

            if (!Path.IsPathRooted(root))
                root = Path.Combine(environment?.ContentRootPath ?? AppContext.BaseDirectory, root);

            return new LocalFileStore(root);
        }

        throw new InvalidOperationException($"FileStore:Provider '{options.Provider}' is not known. Use Local, S3, AzureBlob or None.");
    }
}
