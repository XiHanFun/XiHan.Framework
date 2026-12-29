// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Plugins.OutOfProcess.Tests.Fixtures;

[assembly: AssemblyFixture(typeof(PrivateTempDirectory))]

namespace XiHan.Framework.Plugins.OutOfProcess.Tests.Fixtures;

/// <summary>
/// 整个测试程序集共用的私有临时目录，跑完全部用例后删除
/// </summary>
/// <remarks>
/// 插件进程继承本进程的临时目录：用例让插件崩溃时，它来不及删自己建的套接字目录，留在系统临时目录里会越积越多。xUnit 在第一个用例之前创建它、最后一个用例之后释放它
/// </remarks>
public sealed class PrivateTempDirectory : IDisposable
{
    /// <summary>
    /// 决定临时目录的环境变量
    /// </summary>
    private static readonly string[] _variables = OperatingSystem.IsWindows() ? ["TMP", "TEMP"] : ["TMPDIR"];

    /// <summary>
    /// 这些环境变量原来的值，顺序与 <see cref="_variables"/> 一致
    /// </summary>
    private readonly string?[] _previous = [.. _variables.Select(Environment.GetEnvironmentVariable)];

    /// <summary>
    /// 新建的临时目录
    /// </summary>
    /// <remarks>
    /// 名字取短：Unix 域套接字的路径上限约 100 个字符，插件还要在里面再建一层目录
    /// </remarks>
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("xh-");

    /// <summary>
    /// 把本进程的临时目录换成新建的
    /// </summary>
    public PrivateTempDirectory()
    {
        foreach (var variable in _variables)
        {
            Environment.SetEnvironmentVariable(variable, _directory.FullName);
        }
    }

    /// <summary>
    /// 还原环境变量并删除目录
    /// </summary>
    public void Dispose()
    {
        for (var i = 0; i < _variables.Length; i++)
        {
            Environment.SetEnvironmentVariable(_variables[i], _previous[i]);
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                _directory.Delete(recursive: true);
                return;
            }
            catch (Exception exception) when (attempt < 50 && exception is IOException or UnauthorizedAccessException)
            {
                // 插件进程刚退出时文件句柄可能还没释放，最多等 5 秒；之后还删不掉就是有进程没停，异常原样抛出
                Thread.Sleep(100);
            }
        }
    }
}
