// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Cli.Packaging;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Cli.Tests.Packaging;

/// <summary>
/// 仓库里提交的示例部署产物必须与其清单一致：重新生成后逐文件比较
/// </summary>
public sealed class SampleDeployTests
{
    [Fact]
    public void KubernetesSample_CommittedDeployFolder_MatchesItsManifest()
    {
        var framework = FrameworkWorkspace.Root;
        var sample = Path.Combine(framework, "samples", "KubernetesApp");
        var manifest = AppManifestReader.Read(Path.Combine(sample, "xihan.app.json")).ValueOrThrow();
        var outputDirectory = Path.Combine(sample, "deploy");
        var outputs = Packager.Generate(manifest, sample, outputDirectory, PackKinds.All);

        Assert.NotEmpty(outputs);
        foreach (var output in outputs)
        {
            var path = Path.Combine(outputDirectory, output.Path.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path), $"'{output.Path}' is missing; run xihan pack for samples/KubernetesApp.");
            Assert.Equal(output.Content, File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal));
        }
    }
}
