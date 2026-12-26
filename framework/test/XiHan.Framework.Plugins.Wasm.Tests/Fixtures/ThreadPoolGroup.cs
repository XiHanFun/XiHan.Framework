// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.Plugins.Wasm.Tests.Fixtures;

/// <summary>
/// 占满进程线程池的用例
/// </summary>
/// <remarks>
/// 线程池是进程级的，占满期间别的用例也走不动：不与别的用例并行
/// </remarks>
[CollectionDefinition(nameof(ThreadPoolGroup), DisableParallelization = true)]
public sealed class ThreadPoolGroup;
