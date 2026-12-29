// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;
using IsolationLevel = System.Data.IsolationLevel;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 事务型工作单元
/// </summary>
/// <remarks>
/// 首次写入时经 <see cref="ITenant"/> 在默认连接与已经取用过的连接上开启数据库事务、此后首次取用的连接再补开（只读调用不开事务；开没开见 <see cref="HasTransaction"/>），提交即逐连接提交，回滚即逐连接回滚。客户端可以带多个连接（默认连接与租户分片连接），每种实体由 <see cref="IEntityConnectionSelector"/> 决定落在哪个连接；跨连接的提交是顺序提交，不是两阶段提交。延迟开启让多个只读调用与一个写入调用能在 SQLite 这类单写者数据库上并存。SqlSugar 没有变更跟踪，仓储的每次写入都立即执行。仓储在写入阶段发现并发新增撞上同一标识后把工作单元标为失败（PostgreSQL 系此时事务已中止），此后提交只回滚并返回那个错误，不会提交一个已中止的事务。只读工作单元从不开事务：仓储写入返回 <see cref="PersistenceErrors.ReadOnly"/> 并同样把工作单元标为失败，<see cref="EnsureTransactionAsync"/> 抛出携带它的异常。以 <see cref="UnitOfWorkOptions.Connection"/> 绑定命名连接时只用客户端里那个 <c>ConfigId</c> 的连接：实体必须落在它上面，事务只开在它上面，默认连接不被触及（RFC-0005「命名连接」）。连接配了从库时，只读工作单元读从库（设了 <see cref="UnitOfWorkOptions.ReadsPrimary"/> 的除外），其余工作单元读写都走主库（RFC-0005「读写分离」）。事务用数据库的缺省隔离级别，应用登记了分表实体时 MySQL 连接改用读已提交（ADR-0390）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class SqlSugarUnitOfWork : IUnitOfWork, IAsyncDisposable
{
    /// <summary>
    /// 实体落点规则
    /// </summary>
    private readonly IEntityConnectionSelector _selector;

    /// <summary>
    /// 写入阶段记下的失败
    /// </summary>
    /// <remarks>
    /// 非空时提交只回滚并返回它
    /// </remarks>
    private Error? _failure;

    /// <summary>
    /// 绑定的命名连接
    /// </summary>
    /// <remarks>
    /// 以 <see cref="UnitOfWorkOptions.Connection"/> 开启时为客户端里那个 <c>ConfigId</c> 的连接，否则为 <see langword="null"/>。非空时事务只开在它上面，不经 <see cref="ITenant"/> 牵动其他连接
    /// </remarks>
    private SqlSugarProvider? _bound;

    /// <summary>
    /// 只读但读主库
    /// </summary>
    /// <remarks>
    /// 取自 <see cref="UnitOfWorkOptions.ReadsPrimary"/>，只影响读哪里
    /// </remarks>
    private bool _readsPrimary;

    /// <summary>
    /// 事务开启之前取用过的 MySQL 连接
    /// </summary>
    /// <remarks>
    /// 只在 <see cref="ReadCommittedOnMySql"/> 为真时记，第一次写入时逐个按读已提交开事务
    /// </remarks>
    private readonly HashSet<IAdo> _mySqlConnections = [];

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="client">本作用域的客户端</param>
    /// <param name="selector">实体落点规则</param>
    public SqlSugarUnitOfWork(ISqlSugarClient client, IEntityConnectionSelector selector)
    {
        Client = client ?? throw new ArgumentNullException(nameof(client));
        _selector = selector ?? throw new ArgumentNullException(nameof(selector));
    }

    /// <summary>
    /// 客户端建在哪个租户的分片上
    /// </summary>
    /// <remarks>
    /// 特性登记的工作单元带上它；为空或没有绑定时不核对
    /// </remarks>
    internal SqlSugarShardTenant? Shard { get; init; }

    /// <summary>
    /// MySQL 连接上的事务是否用读已提交
    /// </summary>
    /// <remarks>
    /// 登记了分表实体时由特性置真。写入时缺少的分表由另一个连接建出（<see cref="SplitTableCreation"/>），MySQL 缺省的可重复读只认取快照时已有的表：新表写得进去，同一事务里再读、再改都报表定义已变
    /// </remarks>
    internal bool ReadCommittedOnMySql { get; init; }

    /// <summary>
    /// 本作用域的 SqlSugar 客户端
    /// </summary>
    /// <remarks>
    /// 根连接；多连接时经 <c>AsTenant()</c> 取其他连接
    /// </remarks>
    public ISqlSugarClient Client { get; }

    /// <inheritdoc />
    public UnitOfWorkState State { get; private set; } = UnitOfWorkState.NotStarted;

    /// <inheritdoc />
    public UnitOfWorkOptions Options { get; private set; } = UnitOfWorkOptions.Default;

    /// <summary>
    /// 当前租户
    /// </summary>
    internal string? TenantId => Options.TenantId;

    /// <summary>
    /// 是否只读
    /// </summary>
    internal bool IsReadOnly => Options.IsReadOnly;

    /// <inheritdoc />
    /// <remarks>
    /// 第一次 <see cref="EnsureTransactionAsync"/>（仓储的每次写入都先经它）在客户端连接上开启事务时置真，提交或回滚了事务即复位；多连接时是一个值，任一连接开着事务即为真。为假表示本工作单元尚未写入
    /// </remarks>
    public bool HasTransaction { get; private set; }

    /// <inheritdoc />
    public DomainEventTracker DomainEvents { get; } = new();

    /// <summary>
    /// 取实体类型应使用的连接
    /// </summary>
    /// <remarks>
    /// 由 <see cref="IEntityConnectionSelector"/> 决定。仓储的每个操作都经此取连接。绑定了命名连接的工作单元里，实体不落在那个连接上抛出携带 <see cref="PersistenceErrors.UnknownConnection"/> 的 <see cref="FrameworkException"/>
    /// </remarks>
    /// <param name="entityType">实体类型</param>
    /// <returns>实体所在的连接；落点不符时抛出异常，不返回</returns>
    public ISqlSugarClient ConnectionFor(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        // 按落点规则选连接；会写或要求读主库的工作单元顺带把它钉在主库上
        var connection = _selector.ConnectionFor(entityType, Client);
        PinToPrimary(connection);
        // 没有绑定命名连接：规则选到哪个就用哪个，它的事务由 ITenant 一并开启
        if (_bound is null)
        {
            UseReadCommitted(connection);
            return connection;
        }

        // 绑定连接的工作单元只认这一个连接：实体落在别处时读写会碰到不在事务里、也不该碰的库，按落点错误拒绝
        var placed = ConfigIdOf(connection);
        return string.Equals(placed, ConfigIdOf(_bound), StringComparison.Ordinal)
            ? _bound
            : throw new FrameworkException(PersistenceErrors.UnknownConnection, $"Entity '{entityType.FullName}' is placed on connection '{placed}', but the unit of work is bound to connection '{ConfigIdOf(_bound)}'.");
    }

    /// <inheritdoc />
    public ValueTask BeginAsync(UnitOfWorkOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        // 一个工作单元只能开始一次：已开始、已提交或已回滚的都不能再开始
        if (State != UnitOfWorkState.NotStarted)
        {
            throw new FrameworkException(PersistenceErrors.InvalidUnitOfWorkState, $"The unit of work is in state '{State}' and cannot be started again.");
        }

        // 租户实体落在分片连接上：工作单元的租户必须是这个分片的租户，否则一个租户的行会写进别的租户的库（ADR-0223）
        if (Shard is { IsBound: true } shard && !string.Equals(shard.TenantId, options.TenantId, StringComparison.Ordinal))
        {
            throw new FrameworkException(PersistenceErrors.ShardTenantMismatch, $"The unit of work is for tenant '{options.TenantId ?? "(none)"}', but the SqlSugar client is bound to the shard of tenant '{shard.TenantId}'.");
        }

        // 要绑定命名连接：之后的读写与事务都只在它上面
        if (options.Connection is { } name)
        {
            // 先确认连接在客户端里再开始：取不到就是装配错误，不退回默认连接
            var tenant = Client.AsTenant();
            _bound = tenant.IsAnyConnection(name)
                ? tenant.GetConnection(name)
                : throw new FrameworkException(PersistenceErrors.UnknownConnection, $"The unit of work is bound to connection '{name}', but the SqlSugar client has no connection with that ConfigId.");
        }

        // 核对都通过才激活，并按选项决定读主库还是从库
        Options = options;
        _readsPrimary = options.ReadsPrimary;
        State = UnitOfWorkState.Active;
        PinToPrimary(Client);
        // 绑定的连接同样要决定读主库还是从库
        if (_bound is not null)
        {
            PinToPrimary(_bound);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// 确保数据库事务已开启
    /// </summary>
    /// <remarks>
    /// 写入的声明：仓储在每次写入前调用，直接用 <see cref="Client"/> 或 <see cref="ConnectionFor"/> 写入（<c>Insertable</c>、<c>Updateable</c>、<c>Deleteable</c> 等）之前也要先调用它，写入才在本工作单元的事务里。只读工作单元里抛出携带 <see cref="PersistenceErrors.ReadOnly"/> 的 <see cref="FrameworkException"/> 并把工作单元记为失败，写入不会执行；Transaction 阶段把它转为同码结果
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public async ValueTask EnsureTransactionAsync(CancellationToken cancellationToken)
    {
        // 还没开始或已经收尾：没有可以开事务的工作单元
        if (State != UnitOfWorkState.Active)
        {
            throw new FrameworkException(PersistenceErrors.NoActiveUnitOfWork, $"The unit of work is in state '{State}' and cannot begin a transaction.");
        }

        // 只读工作单元不开事务：直接写入的调用方拿到异常就不会执行写入；同时记下失败，捕获异常后仍去提交的调用方得到同一错误
        if (IsReadOnly)
        {
            Fail(Error.Unexpected(PersistenceErrors.ReadOnly, PersistenceMessages.ReadOnly));
            throw new FrameworkException(PersistenceErrors.ReadOnly, "The unit of work is read-only and does not accept writes.");
        }

        // 只开一次：第一次写入经 ITenant 在已打开的连接上开启事务并置"全连接事务"标记，之后首次触及的连接由 SqlSugar 在取连接时补开事务；
        // 只有一个连接时与 Ado.BeginTran 等价，不另留单连接路径。SqlSugar 的事务 API 不接受取消令牌，进入前先检查取消
        cancellationToken.ThrowIfCancellationRequested();
        if (!HasTransaction)
        {
            // 绑定了命名连接：事务只开在它上面。经 ITenant 开会连默认连接一起开，SQLite 上就要等业务事务释放默认库的写锁——等的可能正是同一请求里的业务事务
            if (_bound is not null)
            {
                await (NeedsReadCommitted(_bound) ? _bound.Ado.BeginTranAsync(IsolationLevel.ReadCommitted) : _bound.Ado.BeginTranAsync()).ConfigureAwait(false);
            }
            else
            {
                UseReadCommitted(Client);
                // MySQL 连接先按读已提交开：随后按缺省级别开启时，跳过已有事务的连接
                foreach (var connection in _mySqlConnections)
                {
                    await connection.BeginTranAsync(IsolationLevel.ReadCommitted).ConfigureAwait(false);
                }

                await Client.AsTenant().BeginTranAsync().ConfigureAwait(false);
            }

            HasTransaction = true;
        }
    }

    /// <inheritdoc />
    public async ValueTask<Result> CommitAsync(CancellationToken cancellationToken)
    {
        // 没开始、已提交或已回滚：没有可以提交的
        if (State != UnitOfWorkState.Active)
        {
            throw new FrameworkException(PersistenceErrors.InvalidUnitOfWorkState, $"The unit of work is in state '{State}' and cannot be committed.");
        }

        // 写入阶段已失败（并发新增撞上同一标识）：调用方忽略了那次失败也不能提交；PostgreSQL 对已中止的事务执行 COMMIT 会静默回滚，提交成功是假象
        if (_failure is { } failure)
        {
            await RollbackAsync(cancellationToken).ConfigureAwait(false);
            return failure;
        }

        // 没有事务说明本工作单元只读过数据，无需提交；多连接按顺序逐个提交，后一个失败时前一个已经提交（顺序提交，不是两阶段提交）
        if (HasTransaction)
        {
            if (_bound is not null)
            {
                await _bound.Ado.CommitTranAsync().ConfigureAwait(false);
            }
            else
            {
                await Client.AsTenant().CommitTranAsync().ConfigureAwait(false);
            }

            HasTransaction = false;
        }

        // 走到这里说明写入已提交，或本来就只读过数据
        State = UnitOfWorkState.Committed;
        return Result.Success();
    }

    /// <inheritdoc />
    public async ValueTask RollbackAsync(CancellationToken cancellationToken)
    {
        // 开过事务才需要回滚数据库；没开过只改状态
        if (HasTransaction)
        {
            await RollbackTransactionAsync().ConfigureAwait(false);
        }

        State = UnitOfWorkState.RolledBack;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // 作用域结束时若事务仍未提交（例如中间件之外的直接使用），释放即回滚
        if (HasTransaction)
        {
            await RollbackTransactionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 让会写的工作单元和要读主库的只读工作单元都走主库
    /// </summary>
    /// <remarks>
    /// SqlSugar 只在有事务时才不读从库，而事务要到第一次写入才开：写入之前的读（判重、取并发戳）读到落后的从库就会做错决定。作用域结束之前都不复位：提交之后同一作用域的读也要看得到刚写的，从库可能还没复制到。其余只读工作单元不走这里，它们的读才走从库
    /// </remarks>
    /// <param name="connection">本工作单元要用到的连接</param>
    private void PinToPrimary(ISqlSugarClient connection)
    {
        // 可以读从库的只读工作单元不处理；没配从库的连接也不必设
        if ((!IsReadOnly || _readsPrimary) && SqlSugarReplicaRules.HasReplicas(connection.CurrentConnectionConfig))
        {
            connection.Ado.IsDisableMasterSlaveSeparation = true;
        }
    }

    /// <summary>
    /// 这个连接上的事务是否要用读已提交
    /// </summary>
    /// <param name="connection">本工作单元要用到的连接</param>
    /// <returns>应用登记了分表实体、连接是 MySQL 为真</returns>
    private bool NeedsReadCommitted(ISqlSugarClient connection)
        => ReadCommittedOnMySql && connection.CurrentConnectionConfig.DbType is DbType.MySql or DbType.MySqlConnector;

    /// <summary>
    /// 让连接上的事务用读已提交，不需要的连接不处理
    /// </summary>
    /// <remarks>
    /// 只用在没有绑定命名连接时：绑定的连接在开事务时直接指定级别
    /// </remarks>
    /// <param name="connection">本工作单元要用到的连接</param>
    private void UseReadCommitted(ISqlSugarClient connection)
    {
        if (!NeedsReadCommitted(connection))
        {
            return;
        }

        var ado = connection.Ado;
        // 事务还没开：先记下，第一次写入时按读已提交开
        if (!HasTransaction)
        {
            _mySqlConnections.Add(ado);
            return;
        }

        // 事务开着时才首次取用的连接，SqlSugar 在取连接时已按缺省级别补开。隔离级别只能在开启时定，趁还没执行过语句重开；应用自己指定过级别的不动
        if (ado.Transaction?.IsolationLevel == IsolationLevel.Unspecified && ado.SqlExecutionTime == TimeSpan.Zero)
        {
            ado.RollbackTran();
            ado.BeginTran(IsolationLevel.ReadCommitted);
        }
    }

    /// <summary>
    /// 回滚已开启的事务
    /// </summary>
    /// <remarks>
    /// 绑定了命名连接时只回滚它，否则经 <see cref="ITenant"/> 回滚全部连接
    /// </remarks>
    private async Task RollbackTransactionAsync()
    {
        // 绑定了命名连接：事务只开在它上面，也只回滚它
        if (_bound is not null)
        {
            await _bound.Ado.RollbackTranAsync().ConfigureAwait(false);
        }
        else
        {
            await Client.AsTenant().RollbackTranAsync().ConfigureAwait(false);
        }

        HasTransaction = false;
    }

    /// <summary>
    /// 连接的 <c>ConfigId</c>（字符串形式）
    /// </summary>
    /// <param name="connection">连接</param>
    /// <returns>连接名；没有设置时为 <see langword="null"/> 或空字符串</returns>
    private static string? ConfigIdOf(ISqlSugarClient connection) => Convert.ToString(connection.CurrentConnectionConfig.ConfigId, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// 标为失败
    /// </summary>
    /// <remarks>
    /// 仓储在写入阶段发现并发新增撞上同一标识、只读工作单元拒绝写入时调用；只记第一次
    /// </remarks>
    /// <param name="error">要记下的失败，提交时原样返回</param>
    internal void Fail(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        _failure ??= error;
    }
}
