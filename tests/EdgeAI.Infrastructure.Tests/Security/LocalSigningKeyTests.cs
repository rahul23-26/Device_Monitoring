using EdgeAI.Infrastructure.Signing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EdgeAI.Infrastructure.Tests.Security;

public sealed class LocalSigningKeyTests
{
    [Fact]
    public async Task Rotated_key_is_still_active_after_a_restart_and_old_keys_stay_trusted()
    {
        var directory = Directory.CreateTempSubdirectory("edgeai-keys").FullName;
        try
        {
            LocalEcdsaSigner Start() => new(Options.Create(new SigningOptions { Local = new LocalSigningOptions { KeyDirectory = directory } }), new ProductionEnvironment(), NullLogger<LocalEcdsaSigner>.Instance, TimeProvider.System);
            string first, second;
            using (var signer = Start())
            {
                first = await signer.GetActiveKeyIdAsync(default);
                second = (await signer.RotateAsync(default)).KeyId;
            }

            using var restarted = Start();
            Assert.Equal(second, await restarted.GetActiveKeyIdAsync(default));
            Assert.NotEmpty(await restarted.SignAsync(new byte[] { 1 }, default));
            Assert.NotNull(await restarted.GetPublicKeyPemAsync(first, default));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class ProductionEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
