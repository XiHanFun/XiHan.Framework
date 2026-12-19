// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Globalization;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Abstractions.Secrets;

/// <summary>
/// 密钥配置的 Provider
/// </summary>
/// <remarks>
/// 构建时一次批量读取映射的密钥，可按周期重读；重读失败的项保留旧值。整体失败（超时、密钥库抛出、条数与请求不一致）在首次读取与重读时一样回调 <see cref="SecretsConfigurationOptions.OnError"/>，首次失败再按 <see cref="SecretsConfigurationOptions.Optional"/> 抛出或为空，不论成败都开始重读
/// </remarks>
internal sealed class SecretsConfigurationProvider : KeyValueConfigurationProvider
{
    /// <summary>
    /// 密钥库
    /// </summary>
    private readonly ISecretStore _store;

    /// <summary>
    /// 选项
    /// </summary>
    private readonly SecretsConfigurationOptions _options;

    /// <summary>
    /// 映射的配置键，顺序固定，与批量请求的名字一一对应
    /// </summary>
    private readonly string[] _keys;

    /// <summary>
    /// 映射的密钥名，与 <see cref="_keys"/> 同序
    /// </summary>
    private readonly SecretName[] _names;

    /// <summary>
    /// 停止重读的信号
    /// </summary>
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>
    /// 重读定时器
    /// </summary>
    private PeriodicTimer? _timer;

    /// <summary>
    /// 重读循环
    /// </summary>
    private Task? _loop;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="store">密钥库</param>
    /// <param name="options">键到密钥名的映射、加载超时与重读间隔等选项</param>
    public SecretsConfigurationProvider(ISecretStore store, SecretsConfigurationOptions options)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _keys = [.. options.Mappings.Keys];
        _names = [.. options.Mappings.Values];
    }

    /// <inheritdoc />
    public override void Load()
    {
        // IConfigurationProvider.Load 是同步契约：在线程池上执行批量读取并等待，受 LoadTimeout 约束
        using var timeout = new CancellationTokenSource(_options.LoadTimeout);
        IReadOnlyList<Result<SecretValue>>? lookups = null;
        Exception? thrown = null;
        string? reason;
        try
        {
            lookups = Task.Run(() => _store.GetAsync(_names, timeout.Token).AsTask(), CancellationToken.None).GetAwaiter().GetResult();
            reason = lookups.Count == _names.Length ? null : Miscounted(lookups.Count);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            // 到了加载时限：记成加载超时，后面与其他整体失败一样处理
            reason = "load timeout";
        }
        catch (Exception exception)
        {
            // 密钥库按契约应逐项返回失败；整体抛出的异常与超时一样走 OnError 与 Optional，而不是绕过它们直接让构建失败
            (thrown, reason) = (exception, exception.Message);
        }

        // 整批都没读到（超时、抛出或条数不符）：先报告，再看这个源能不能缺
        if (reason is not null)
        {
            var error = Unavailable(reason);
            Report(error);
            // 不是可选的源：让配置构建失败，应用不会带着缺失的密钥启动
            if (!_options.Optional)
            {
                throw new FrameworkException(error.Code, $"Secrets for configuration keys '{string.Join("', '", _keys)}' could not be loaded ({error.Code}: {reason}).", thrown);
            }
        }
        else
        {
            Apply(lookups!, initial: true);
        }

        // 可选的首次失败之后照常重读：失败的项此时为空，之后第一次读到即装入
        if (_options.RefreshInterval is { } interval && _loop is null)
        {
            _timer = new PeriodicTimer(interval, _options.Clock);
            var (timer, stopping) = (_timer, _stopping.Token);
            _loop = Task.Run(() => RefreshAsync(timer, stopping), CancellationToken.None);
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        // 先停重读循环与定时器，再由基类释放重载令牌
        if (disposing)
        {
            _stopping.Cancel();
            _timer?.Dispose();
            _stopping.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// 把逐项结果写进键值表
    /// </summary>
    /// <remarks>
    /// 调用方已核对条数。首次时失败项按 <see cref="SecretsConfigurationOptions.Optional"/> 决定跳过或抛出；重读时失败项保留旧值
    /// </remarks>
    /// <param name="lookups">与映射的密钥名一一对应的结果</param>
    /// <param name="initial">是否为首次读取；重读时为假</param>
    private void Apply(IReadOnlyList<Result<SecretValue>> lookups, bool initial)
    {
        // 首次从空表开始；重读从现有键值开始，没读到的项自然保留旧值
        var data = initial ? new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) : Snapshot();
        List<string>? failed = null;
        string? firstCode = null;
        // 逐项处理：读到的写入新值，没读到的先报告
        for (var i = 0; i < _keys.Length; i++)
        {
            // 读到了：写到它对应的配置键
            if (lookups[i].TryGetValue(out var secret))
            {
                data[_keys[i]] = secret.Value;
                continue;
            }

            var error = lookups[i].Error!;
            Report(error);
            // 首次读取且不是可选的：先记下来，看完全部再一起报错
            if (initial && !_options.Optional)
            {
                (failed ??= []).Add(_keys[i]);
                firstCode ??= error.Code;
            }
        }

        // 有必需的密钥没读到：让配置构建失败，一次列出全部缺的配置键
        if (failed is not null)
        {
            throw new FrameworkException(firstCode!, $"Secrets for configuration keys '{string.Join("', '", failed)}' could not be loaded ({firstCode}).");
        }

        Replace(data, notify: !initial);
    }

    /// <summary>
    /// 条数与请求不一致时的原因
    /// </summary>
    /// <param name="count">密钥库返回的结果数</param>
    /// <returns>英文说明，写明返回数与请求数</returns>
    private string Miscounted(int count)
        => string.Create(CultureInfo.InvariantCulture, $"the secret store returned {count} results for {_names.Length} names");

    /// <summary>
    /// 密钥库整体不可达的失败，原因写进参数
    /// </summary>
    /// <param name="reason">读不到的原因，英文，写进错误参数</param>
    /// <returns>密钥库不可用的错误</returns>
    private static Error Unavailable(string reason)
        => Error.Unavailable(ConfigurationErrors.SecretsUnavailable, ConfigurationMessages.SecretsUnavailable, MessageArguments.Of(("reason", reason)));

    /// <summary>
    /// 回调 <see cref="SecretsConfigurationOptions.OnError"/>
    /// </summary>
    /// <remarks>
    /// 回调是唯一的报告渠道，它自己抛出的异常没有更上一层可报告，丢弃：不改变首次读取的结果，也不终止重读
    /// </remarks>
    /// <param name="error">要报告的失败</param>
    private void Report(Error error)
    {
        try
        {
            _options.OnError?.Invoke(error);
        }
        catch (Exception)
        {
            // 丢弃：见 remarks
        }
    }

    /// <summary>
    /// 周期性重读
    /// </summary>
    /// <remarks>
    /// 失败只回调，不丢弃已有数据：逐项失败的项保留旧值，整体失败（密钥库抛出、条数不符）保留全部旧值。停止之后的任何异常都不再报告
    /// </remarks>
    /// <param name="timer">重读定时器，由本 Provider 释放</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async Task RefreshAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            // 每到一个重读间隔就整批重读一次，直到停止
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                IReadOnlyList<Result<SecretValue>> lookups;
                try
                {
                    lookups = await _store.GetAsync(_names, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception) when (cancellationToken.IsCancellationRequested)
                {
                    // 停止引起的异常：直接结束，不报告
                    return;
                }
                catch (Exception exception)
                {
                    // 密钥库按契约应逐项返回失败；整体抛出时同样只报告一次，保留旧值
                    Report(Unavailable(exception.Message));
                    continue;
                }

                // 读取途中已经停止：结果作废
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                if (lookups.Count != _names.Length)
                {
                    // 条数不符时逐项对不上配置键：整体报告一次，保留旧值
                    Report(Unavailable(Miscounted(lookups.Count)));
                    continue;
                }

                Apply(lookups, initial: false);
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // 停止：等待被取消，或释放与最后一次写回交错
        }
    }
}
