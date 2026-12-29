// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using SqlSugar;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 按实体协议配置 SqlSugar 的实体映射
/// </summary>
/// <remarks>
/// 实体不需要继承 SqlSugar 基类或标注 <c>[SugarColumn]</c>。<c>Id</c> 是主键（是否自增沿用实体自己的声明），<see cref="IHasConcurrencyStamp"/> 的并发戳长度 32，字符串列的长度按 <see cref="StringLengthAttribute"/> / <see cref="MaxLengthAttribute"/>，<see cref="LongTextAttribute"/>（或无参的 <c>[MaxLength]</c>）为长文本类型，<see cref="DateTimeOffset"/> 按 UTC 时刻往返，可空值类型与可空引用类型的列可空，没有公开 setter 的属性与集合属性不映射到列，实体上的 <see cref="EntityIndexAttribute"/> 在 <c>InitTables</c> 时建成索引（见 <see cref="ConfigureIndexes"/>，软删除实体的部分唯一索引由 <see cref="InitTables"/> 补建）；经 <see cref="Apply"/> 施加时，PostgreSQL 上非可空的数值 / 枚举 / 布尔 / Guid 列另带 CLR 缺省值，<c>InitTables</c> 才能给已有行的表加这类列（见 <see cref="ConfigureDefault"/>），字符串的 <c>Contains</c> / <c>StartsWith</c> / <c>EndsWith</c> 按字面匹配，PostgreSQL 的连接固定 <c>standard_conforming_strings = on</c>（见 <see cref="Apply"/>）。由本特性创建客户端时自动应用；应用自己注册 <c>ISqlSugarClient</c> 时，须在创建客户端前对 <c>ConnectionConfig</c> 调用 <see cref="Apply"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class SqlSugarConventions
{
    /// <summary>
    /// 判定引用类型属性可空性的上下文
    /// </summary>
    /// <remarks>
    /// 不是线程安全的（内部缓存不加锁），只经 <see cref="IsNullableReference"/> 加锁使用
    /// </remarks>
    private static readonly NullabilityInfoContext _nullability = new();

    /// <summary>
    /// 在连接配置上施加协议约定
    /// </summary>
    /// <remarks>
    /// 登记实体服务、表服务回调与字符串匹配的翻译，并固定 PostgreSQL 会话的字面量规则与时区。配置里已有的回调先执行，本约定之后施加：列约定挂在 <c>EntityService</c>，索引挂在 <c>EntityNameService</c>。<c>string.Contains</c> / <c>StartsWith</c> / <c>EndsWith</c> 以同名的外部函数（<c>SqlFuncServices</c>）接管翻译，在 SQLite、PostgreSQL、MySQL、SQL Server、Oracle 上译成按字面匹配的 <c>LIKE … ESCAPE '!'</c>——实参里的 <c>%</c>、<c>_</c>（SQL Server 还有 <c>[</c>）与反斜杠不再是通配符或转义符；经仓储的规约与直接用这个客户端的查询都一样；需要通配的查询用 <c>SqlFunc.Like</c>。列表里已有同名的外部函数时以它为准（应用自己的 <c>SqlFuncServices</c> 在调用本方法之前设好；之后整体替换列表会丢掉这三个翻译）。数据库类型是 PostgreSQL 时，连接串（含读写分离的从库连接串）的启动参数 <c>Options</c> 追加 <c>-c standard_conforming_strings=on</c>：SqlSugar 在多行写入、批量更新、按主键删除、<c>In</c> 与集合 <c>Contains</c> 里内联的字符串字面量只在它为 on 时正确，库或角色把它设成 off 时含反斜杠的值会让语句出错或被静默改掉；连接串还写上 <c>Timezone=UTC</c>：时刻按 UTC 写入，会话时区不是 UTC 时服务器把它们换算成别的时刻（ADR-0364）；数据库类型与连接串要在调用本方法之前设好，之后再改的连接串不带这两项。列约定随数据库类型而变，SqlSugar 的实体映射缓存却只按实体类型与 <c>ConfigId</c> 区分：这里把配置的反射信息缓存（<c>ReflectionInoCacheService</c>，应用设过的也一样）包一层，键带上数据库类型，<c>ConfigId</c> 相同的不同库各建各的映射。首次调用时给 SqlSugar 装上进程级的建分表扩展点：PostgreSQL、MySQL、SQL Server、Oracle 上缺少的分表在写入前用独立连接建好，不放进写入的事务，事务回滚后空表留下（ADR-0390）；再装上换文本参数的扩展点：仓储写入多行时文本按参数传，应用直接用客户端的写入不变（ADR-0100）。返回同一配置以便链式调用
    /// </remarks>
    /// <param name="config">要施加约定的连接配置，直接改在它上面；数据库类型与连接串要先设好</param>
    /// <returns>传入的同一个配置</returns>
    /// <exception cref="ArgumentException">PostgreSQL 连接串的启动参数把 <c>standard_conforming_strings</c> 设成了 on 以外的值，或把会话时区设成了 UTC 以外的时区</exception>
    public static ConnectionConfig Apply(ConnectionConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        // 缺少的分表在写入前用独立连接建好，不放进写入的事务（ADR-0390）
        SplitTableCreation.Install();
        // 仓储写入多行时文本按参数传，不拼成字面量（ADR-0100）
        TextParameters.Install();
        if (config.DbType == DbType.PostgreSQL)
        {
            // SqlSugar 内联的字符串字面量按 standard_conforming_strings = on 转义（ADR-0100），写入的时刻按 UTC 解释（ADR-0364）：用启动参数固定这两项，库、角色与服务器上的缺省值不再起作用
            if (!string.IsNullOrWhiteSpace(config.ConnectionString))
            {
                config.ConnectionString = PostgreSqlStartupOptions.Enforce(config.ConnectionString);
            }

            // 读写分离的从库连接串同样要固定这两项
            foreach (var replica in config.SlaveConnectionConfigs ?? [])
            {
                if (!string.IsNullOrWhiteSpace(replica.ConnectionString))
                {
                    replica.ConnectionString = PostgreSqlStartupOptions.Enforce(replica.ConnectionString);
                }
            }
        }

        // 权重全为 0 时 SqlSugar 的读路由对空集合取随机数直接抛异常；HitRate 是字段，从配置绑定的列表也可能带着 0
        foreach (var replica in config.SlaveConnectionConfigs ?? [])
        {
            if (replica.HitRate <= 0)
            {
                replica.HitRate = SqlSugarReplicaOptions.StandardHitRate;
            }
        }

        config.ConfigureExternalServices ??= new ConfigureExternalServices();
        // SqlSugar 的实体映射按类型与 ConfigId 缓存、进程内共用，下面的列约定却随数据库类型而变：键加上数据库类型，ConfigId 相同的不同库各建各的映射（ADR-0248）
        if (config.ConfigureExternalServices.ReflectionInoCacheService is not DbTypeScopedReflectionCache)
        {
            config.ConfigureExternalServices.ReflectionInoCacheService = new DbTypeScopedReflectionCache(config.ConfigureExternalServices.ReflectionInoCacheService, config);
        }

        // SqlSugar 把这三个方法译成不转义的 LIKE，实参里的通配符会误匹配；同名外部函数先于内置翻译被查到（ADR-0098）
        LiteralStringMatching.Register(config.ConfigureExternalServices);
        // 列级回调：先执行配置里已有的，再依次施加本约定的通用、时间、文本与缺省值规则
        var previous = config.ConfigureExternalServices.EntityService;
        config.ConfigureExternalServices.EntityService = (property, column) =>
        {
            previous?.Invoke(property, column);
            Configure(property, column);
            // 数据库类型在回调执行时读取：应用可能在 Apply 之后才设置它
            ConfigureTimestamp(property, column, config.DbType);
            ConfigureText(property, column, config.DbType);
            ConfigureDefault(property, column, config.DbType);
        };
        // 表级回调先让已有的回调定下表名，索引名再按最终的表名推出
        var previousEntity = config.ConfigureExternalServices.EntityNameService;
        config.ConfigureExternalServices.EntityNameService = (type, entity) =>
        {
            previousEntity?.Invoke(type, entity);
            ConfigureIndexes(type, entity);
        };
        return config;
    }

    /// <summary>
    /// 把实体上的 <see cref="EntityIndexAttribute"/> 登记为 SqlSugar 的索引
    /// </summary>
    /// <remarks>
    /// 名字与列由 <see cref="EntityIndexes.Resolve"/> 按表名推出（表名取此刻的映射：<c>[SugarTable]</c> 或此前回调改过的名字），转成 <see cref="SugarIndexAttribute"/> 加进实体信息，<c>CodeFirst.InitTables</c> 建表后按名字查不到才建（已有的索引不改、不删）。实体自己的 <c>[SugarIndex]</c> 与之同名时以实体的为准。软删除实体的唯一索引只约束未删除的行（<see cref="EntityIndex.ExcludesDeleted"/>），SqlSugar 的索引写不出条件，不登记在这里，由 <see cref="InitTables"/> 在建表之后补建。分表实体（<c>[SplitTable]</c>）不支持：SqlSugar 按分表改写索引名时会就地改动缓存里的特性，名字随建表次数变化，分表实体直接用 <c>[SugarIndex]</c> 与 <c>{split_table}</c> 占位符
    /// </remarks>
    /// <param name="entityType">实体类型</param>
    /// <param name="entity">SqlSugar 的实体信息，索引加进它里面</param>
    /// <exception cref="InvalidOperationException">索引声明不合法（见 <see cref="EntityIndexes"/>）</exception>
    /// <exception cref="NotSupportedException">分表实体声明了索引</exception>
    public static void ConfigureIndexes(Type entityType, EntityInfo entity)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(entity);
        // SqlSugar 对承载字典更新的 BCL 类型也调用表服务，它们没有索引声明
        if (IsBclType(entityType))
        {
            return;
        }

        var indexes = EntityIndexes.Resolve(entityType, entity.DbTableName);
        // 没有声明索引：什么都不用登记
        if (indexes.Count == 0)
        {
            return;
        }

        // 分表实体的索引名要随分表变化，这里推不出来：报错并指出写法
        if (entityType.IsDefined(typeof(SplitTableAttribute), inherit: false))
        {
            throw new NotSupportedException($"Entity '{entityType.FullName}' is a split table; declare its indexes with SqlSugar's [SugarIndex] and the '{{split_table}}' placeholder instead of [EntityIndex].");
        }

        entity.Indexs ??= [];
        foreach (var index in indexes)
        {
            // 部分唯一索引交给 SqlSugar 会被建成没有条件的普通唯一索引（已删除的行也受约束），这里不登记，建表之后另行建出
            if (index.ExcludesDeleted)
            {
                continue;
            }

            // 实体自己用 SqlSugar 的特性声明了同名索引：以它为准
            if (entity.Indexs.Exists(existing => string.Equals(existing.IndexName, index.Name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            // 列按属性名给出，SqlSugar 建索引时换成列名；全部升序（数据库可以反向扫描索引，单列降序不必单建）
            entity.Indexs.Add(new SugarIndexAttribute(index.Name, [.. index.Properties], [.. index.Properties.Select(static _ => OrderByType.Asc)], index.IsUnique));
        }
    }

    /// <summary>
    /// 按约定为实体建表，并补建软删除实体的部分唯一索引
    /// </summary>
    /// <remarks>
    /// 普通实体与分表实体各走 SqlSugar 的建表入口，之后补建部分唯一索引。在客户端当前的连接上建，每个实体的表先开事务再建（连接上已有事务时在其中建），与分表写入按需建表同一锁序（ADR-0385）；特性开着 <c>InitTables</c> 时按实体的落点逐个连接调用它，应用自己建表（租户独立库、迁移工具）也要经它而不是直接调 <c>CodeFirst.InitTables</c>，否则软删除实体的唯一索引建不出来。部分唯一索引只约束未删除的行：PostgreSQL、SQLite、SQL Server 带条件（<c>WHERE IsDeleted = false</c>），MySQL（8.0.13 起）与 Oracle 是函数索引（ADR-0249）；连接的数据库类型不支持而实体声明了它时，在建任何表之前抛出，不建出缺了唯一约束的表。这批实体里两个实体的 <c>[EntityIndex]</c> 同名（不区分大小写，多半是显式给的名字撞了）同样在建表之前抛出：PostgreSQL、SQLite 与 Oracle 的索引名按架构唯一，按名字查到已有的就跳过，后建的那张表会静默少一个索引。已有同名的索引不改、不删（从此前的预览升级、库里已有带 <c>IsDeleted</c> 列的同名唯一索引的，要手动删掉旧索引再建）
    /// </remarks>
    /// <param name="client">要建表的连接</param>
    /// <param name="entityTypes">实体类型；带 <c>[SplitTable]</c> 的走分表的建表入口</param>
    /// <exception cref="FrameworkException">有实体声明了部分唯一索引而连接的数据库类型不支持（<see cref="PersistenceErrors.NotSupported"/>）</exception>
    /// <exception cref="InvalidOperationException">两个实体的索引同名，或索引声明不合法（见 <see cref="EntityIndexes"/>）</exception>
    public static void InitTables(ISqlSugarClient client, params Type[] entityTypes)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(entityTypes);
        // 先核对再建表：不支持部分索引的库上不建出缺了唯一约束的表
        var dbType = client.CurrentConnectionConfig.DbType;
        if (!PartialUniqueIndexes.IsSupported(dbType) && entityTypes.Where(PartialUniqueIndexes.Declares).ToList() is { Count: > 0 } declaring)
        {
            throw PartialUniqueIndexes.NotSupported(declaring.Select(type => (type, dbType)));
        }

        // 分表实体走分表的建表入口（按当前周期建第一张表，之后的分表由写入时按需建出），普通实体走常规建表；分表实体不支持 [EntityIndex]，没有部分唯一索引
        var split = Array.FindAll(entityTypes, static type => type.IsDefined(typeof(SplitTableAttribute), inherit: false));
        var plain = Array.FindAll(entityTypes, static type => !type.IsDefined(typeof(SplitTableAttribute), inherit: false));
        EnsureDistinctIndexNames(client, plain);
        foreach (var type in plain)
        {
            InTransaction(client, () => client.CodeFirst.InitTables([type]));
        }

        foreach (var type in plain)
        {
            PartialUniqueIndexes.Create(client, type);
        }

        foreach (var type in split)
        {
            InTransaction(client, () => client.CodeFirst.SplitTables().InitTables([type]));
        }
    }

    /// <summary>
    /// 先开事务再建一个实体的表
    /// </summary>
    /// <remarks>
    /// SqlSugar 建表先进进程级的建表锁、再在连接上没有事务时开事务；分表首写在写事务里按需建表，先有库的写锁、再进同一把建表锁。
    /// SQLite 开事务即拿整库的写锁：同一个库上两边各持一把、等另一把，只有建表一侧有忙等超时，等满后以 <c>database is locked</c> 失败（ADR-0385）。
    /// 这里先开事务，建表与分表首写同为「库的写锁 → 建表锁」。连接上已有事务时由它的持有者提交，照 SqlSugar 原样在其中建
    /// </remarks>
    /// <param name="client">要建表的连接</param>
    /// <param name="create">建表</param>
    private static void InTransaction(ISqlSugarClient client, Action create)
    {
        // 连接上已有事务：在其中建，提交与回滚由开它的一方决定
        if (client.Ado.Transaction is not null)
        {
            create();
            return;
        }

        // 自己开的事务自己收尾：成功即提交
        client.Ado.BeginTran();
        try
        {
            create();
            client.Ado.CommitTran();
        }
        catch
        {
            // 建表失败：撤回本次开的事务，异常原样抛出
            client.Ado.RollbackTran();
            throw;
        }
    }

    /// <summary>
    /// 核对这批实体的 <c>[EntityIndex]</c> 不跨实体同名
    /// </summary>
    /// <remarks>
    /// 推出的名字带表名，不会跨实体相同；显式给的名字可能相同（ADR-0249）。同一实体在入参里出现两次不算
    /// </remarks>
    /// <param name="client">要建表的连接，表名从它的映射取</param>
    /// <param name="entityTypes">要一起建表的实体类型</param>
    private static void EnsureDistinctIndexNames(ISqlSugarClient client, Type[] entityTypes)
    {
        // 名字不区分大小写：PostgreSQL 折成小写、Oracle 存成大写，只差大小写的两个名字在那里是同一个
        var owners = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in entityTypes)
        {
            foreach (var index in EntityIndexes.Resolve(type, client.EntityMaintenance.GetEntityInfo(type).DbTableName))
            {
                // 名字已被另一个实体用了：报错，否则第二个索引会静默建不出来
                if (!owners.TryAdd(index.Name, type) && owners[index.Name] != type)
                {
                    throw new InvalidOperationException($"Entities '{owners[index.Name].FullName}' and '{type.FullName}' both declare an index named '{index.Name}'; index names are unique per schema on PostgreSQL, SQLite and Oracle, so the second index would silently not be created.");
                }
            }
        }
    }

    /// <summary>
    /// 日期时间列的小数秒精度
    /// </summary>
    internal const int TimestampPrecision = 6;

    /// <summary>
    /// 给日期时间列定小数秒精度
    /// </summary>
    /// <remarks>
    /// SqlSugar 把 <see cref="DateTimeOffset"/> 与 <see cref="DateTime"/> 在 MySQL 上建成 <c>datetime</c>、在 Oracle 上建成 <c>DATE</c>，都只到秒，同一秒内写入的行按时间排序不确定、时刻比较也只到秒；SQL Server 上的 <see cref="DateTime"/> 建成 <c>datetime</c>，只到 1/300 秒。这里改成 MySQL <c>datetime(6)</c>、Oracle <c>timestamp(6)</c>、SQL Server（只 <see cref="DateTime"/>）<c>datetime2(6)</c>，与 PostgreSQL 的 <c>timestamptz</c> 同为微秒（<see cref="TimestampPrecision"/>）。实体自己的 <c>[SugarColumn(ColumnDataType)]</c> 已给列类型时不动。SQL Server 的 <c>datetimeoffset</c> 已到 100 纳秒，但 SqlClient 把 <see cref="System.Data.DbType.DateTime"/> 的参数当 <c>datetime</c> 传，所以 SQL Server 上两种类型的写入参数都按 <c>datetime2</c> 传。PostgreSQL 与 SQLite 不受影响。列类型只影响建表与加列，已经建成的列不随之改变
    /// </remarks>
    /// <param name="property">实体的属性</param>
    /// <param name="column">该属性的列信息，规则直接写在它上面</param>
    /// <param name="dbType">连接的数据库类型</param>
    internal static void ConfigureTimestamp(PropertyInfo property, EntityColumnInfo column, DbType dbType)
    {
        // 不是实体自己的属性，或这一列不映射：不处理
        if (IsBclMember(property) || column.IsIgnore)
        {
            return;
        }

        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        // SqlClient 把 DbType.DateTime 的参数当 datetime 传，写进列之前就只剩 1/300 秒：SQL Server 上写入参数一律按 datetime2
        if (dbType == DbType.SqlServer && type == typeof(DateTimeOffset) && Equals(column.SqlParameterDbType, typeof(DateTimeOffsetConverter)))
        {
            column.SqlParameterDbType = typeof(SqlServerDateTimeOffsetConverter);
        }
        else if (dbType == DbType.SqlServer && type == typeof(DateTime) && column.SqlParameterDbType is null)
        {
            // 同样的原因：没有配转换器的 DateTime 列也改按 datetime2 传参
            column.SqlParameterDbType = System.Data.DbType.DateTime2;
        }

        // 实体自己写了列类型：不改
        if (!string.IsNullOrEmpty(column.DataType))
        {
            return;
        }

        // 类型与精度分开给：写成 "datetime(6)" 时 SqlSugar 每次 InitTables 都判为列类型不同、重发一次改列
        var dataType = dbType switch
        {
            DbType.MySql when type == typeof(DateTimeOffset) || type == typeof(DateTime) => "datetime",
            DbType.Oracle when type == typeof(DateTimeOffset) || type == typeof(DateTime) => "timestamp",
            DbType.SqlServer when type == typeof(DateTime) => "datetime2",
            _ => null,
        };
        // 这个数据库与类型需要提高精度才改，其余沿用 SqlSugar 的缺省
        if (dataType is not null)
        {
            column.DataType = dataType;
            column.Length = TimestampPrecision;
        }
    }

    /// <summary>
    /// Oracle 与 SQL Server 上字符串列存 Unicode、按字符计长
    /// </summary>
    /// <remarks>
    /// SqlSugar 在这两种库上把字符串建成 <c>varchar(n)</c>：SQL Server 的 <c>varchar</c> 按排序规则的代码页存，汉字写进去变成 <c>?</c>；Oracle 的长度按库的缺省是字节数，AL32UTF8 的库里一个汉字 3 字节，<c>[StringLength(n)]</c> 的 n 个字符装不下。它自己的 <c>SqlServerCodeFirstNvarchar</c> / <c>OracleCodeFirstNvarchar2</c> 开关是连接级的，Oracle 的只管建表、不管加列。这里把有长度的字符串列定为 SQL Server <c>nvarchar(n)</c>（超过 4000 时是 <c>nvarchar(max)</c>）、Oracle <c>nvarchar2(n)</c>（最长 2000，更长的用 <c>[LongText]</c>，即 <c>clob</c>）。实体自己给了列类型的不动
    /// </remarks>
    /// <param name="property">实体的属性</param>
    /// <param name="column">该属性的列信息，规则直接写在它上面</param>
    /// <param name="dbType">连接的数据库类型</param>
    internal static void ConfigureText(PropertyInfo property, EntityColumnInfo column, DbType dbType)
    {
        // 只处理有长度、又没有写明列类型的字符串列
        if (IsBclMember(property)
            || column.IsIgnore
            || property.PropertyType != typeof(string)
            || column.Length <= 0
            || !string.IsNullOrEmpty(column.DataType))
        {
            return;
        }

        // 换成存 Unicode、按字符计长的类型；其余数据库不变
        column.DataType = dbType switch
        {
            DbType.SqlServer => "nvarchar",
            DbType.Oracle => "nvarchar2",
            _ => column.DataType,
        };
    }

    /// <summary>
    /// PostgreSQL 上给非可空的数值、枚举、布尔与 <see cref="Guid"/> 列配 CLR 缺省值
    /// </summary>
    /// <remarks>
    /// <c>0</c>、<c>false</c>、全零 Guid。实体自己的 <c>[SugarColumn(DefaultValue)]</c>、列类型或转换器已声明时不动，主键与自增列不配。作用是让 <c>InitTables</c> 能给已有行的表加这类列：没有缺省值时 SqlSugar 直接 <c>ADD COLUMN … NOT NULL</c>，PostgreSQL 以 23502 拒绝；有缺省值时它先加可空列、用缺省值回填、再设 NOT NULL。只影响建表与加列，不影响写入（写入总带全部列的值）。代价是此后每次 <c>InitTables</c> SqlSugar 都会对这些列重发一次 <c>SET DEFAULT</c>，所以 <c>InitTables</c> 宜只在开发与测试开启。不配的情况：SQLite（SqlSugar 加列本来就是可空列、旧行读回 CLR 缺省值；给了缺省值反而会走它的重建列流程，布尔列读回失败）、其他数据库（未验证）、非可空字符串（SqlSugar 把空串缺省值当成没有）、日期时间类型（没有可移植的缺省值）。这些列加到已有行的表上时声明成可空，或重建开发库 / 走迁移脚本
    /// </remarks>
    /// <param name="property">实体的属性</param>
    /// <param name="column">该属性的列信息，规则直接写在它上面</param>
    /// <param name="dbType">连接的数据库类型</param>
    internal static void ConfigureDefault(PropertyInfo property, EntityColumnInfo column, DbType dbType)
    {
        // 只处理 PostgreSQL 上不可空的普通列；可空、主键、自增或实体自己声明过的都不动
        if (dbType != DbType.PostgreSQL
            || IsBclMember(property)
            || column.IsIgnore
            || column.IsNullable
            || column.IsPrimarykey
            || column.IsIdentity
            || !string.IsNullOrEmpty(column.DefaultValue)
            || !string.IsNullOrEmpty(column.DataType)
            || column.SqlParameterDbType is not null)
        {
            return;
        }

        // 枚举按它的底层整数类型取缺省值
        var type = property.PropertyType.IsEnum ? Enum.GetUnderlyingType(property.PropertyType) : property.PropertyType;
        // 有可移植缺省值的类型才配，其余留空
        column.DefaultValue = Type.GetTypeCode(type) switch
        {
            TypeCode.Boolean => "false",
            TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32
                or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal => "0",
            _ when type == typeof(Guid) => Guid.Empty.ToString(),
            _ => null,
        };
    }

    /// <summary>
    /// 对单个属性施加约定
    /// </summary>
    /// <param name="property">实体的属性</param>
    /// <param name="column">该属性的列信息，约定直接写在它上面</param>
    public static void Configure(PropertyInfo property, EntityColumnInfo column)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(column);
        // SqlSugar 内部类型的属性：原样交还
        if (IsBclMember(property))
        {
            return;
        }

        // 没有公开 setter 的属性（领域事件缓冲等只读视图）与集合属性不是列
        if (property.SetMethod is not { IsPublic: true } || IsCollection(property.PropertyType))
        {
            column.IsIgnore = true;
            return;
        }

        // Id 是主键；是否自增沿用实体自己的 [SugarColumn(IsIdentity)]（默认不自增，标识由 IIdGenerator 生成），迁移来的自增表不被改掉
        if (string.Equals(property.Name, nameof(IEntity<>.Id), StringComparison.Ordinal))
        {
            column.IsPrimarykey = true;
        }

        // 并发戳由 PersistenceConventions.NewStamp 生成，是 32 位十六进制，长度与之对齐
        if (string.Equals(property.Name, nameof(IHasConcurrencyStamp.ConcurrencyStamp), StringComparison.Ordinal) && property.PropertyType == typeof(string))
        {
            column.Length = 32;
        }

        // 字符串列的长度：[LongText] → 数据库的长文本类型（PostgreSQL text、SQL Server nvarchar(max) 等）；[StringLength(n)] / [MaxLength(n)] → 长度 n（无参 [MaxLength] 也按长文本，
        // 但它的构造函数带 RequiresUnreferencedCode，框架自己的记录用 [LongText]）；实体自己的 [SugarColumn] 已给长度或类型时不动
        // 没有注解的字符串列沿用 SqlSugar 的默认（PostgreSQL 为 varchar(255)，超长写入整批失败），框架的数据库记录全部显式标注
        if (property.PropertyType == typeof(string) && column.Length == 0 && string.IsNullOrEmpty(column.DataType))
        {
            if (property.IsDefined(typeof(LongTextAttribute), inherit: true))
            {
                column.DataType = StaticConfig.CodeFirst_BigString;
            }
            else if (property.GetCustomAttribute<StringLengthAttribute>() is { MaximumLength: > 0 } stringLength)
            {
                // 有长度注解：列长取注解里的字符数
                column.Length = stringLength.MaximumLength;
            }
            else if (property.GetCustomAttribute<MaxLengthAttribute>() is { } maxLength)
            {
                // 写了长度的按长度建列，没写的表示不限长，用长文本类型
                if (maxLength.Length > 0)
                {
                    column.Length = maxLength.Length;
                }
                else
                {
                    column.DataType = StaticConfig.CodeFirst_BigString;
                }
            }
        }

        // DateTimeOffset 经转换器按 UTC 时刻往返；SqlSugar 默认按本地时间处理会改变时刻
        var underlying = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (underlying == typeof(DateTimeOffset))
        {
            column.SqlParameterDbType = typeof(DateTimeOffsetConverter);
        }

        // Nullable<T> 值类型与可空引用类型（string?）的列可空：SqlSugar 的 CodeFirst 不从类型推断可空，需要显式告诉它
        if (Nullable.GetUnderlyingType(property.PropertyType) is not null
            || (!property.PropertyType.IsValueType && IsNullableReference(property)))
        {
            column.IsNullable = true;
        }
    }

    /// <summary>
    /// 引用类型属性是否声明为可空（<c>string?</c> 等）
    /// </summary>
    /// <param name="property">引用类型的属性</param>
    /// <returns>声明为可空为真；没有可空标注时为假</returns>
    private static bool IsNullableReference(PropertyInfo property)
    {
        // NullabilityInfoContext 的缓存是不加锁的字典：多个客户端会并发地首次建实体映射（并行的请求、并行的测试），
        // 共用的上下文不加锁时字典被并发写坏，建映射抛出“已添加了具有相同键的项”，启动或第一次查询随之失败
        lock (_nullability)
        {
            return _nullability.Create(property).WriteState == NullabilityState.Nullable;
        }
    }

    /// <summary>
    /// 属性是否声明在 BCL 类型上（命名空间 <c>System</c> 或 <c>System.*</c>）
    /// </summary>
    /// <remarks>
    /// SqlSugar 对它内部承载字典更新的 <c>Dictionary&lt;string, object&gt;</c> 也调用实体服务：约定只管实体，这类属性原样交还——否则 <c>Count</c>（没有公开 setter）被标成忽略列，字典更新里名为 <c>count</c> 的列被丢掉，更新没有列可写，SqlSugar 报"Update List&lt;T&gt; need Primary key"
    /// </remarks>
    /// <param name="property">属性</param>
    /// <returns>声明在 BCL 类型上为真</returns>
    private static bool IsBclMember(PropertyInfo property)
        => property.DeclaringType is { } type && IsBclType(type);

    /// <summary>
    /// 类型是否在 BCL 命名空间（<c>System</c> 或 <c>System.*</c>）里
    /// </summary>
    /// <param name="type">类型</param>
    /// <returns>在 BCL 命名空间里为真</returns>
    private static bool IsBclType(Type type)
        => type.Namespace is { } ns && (string.Equals(ns, "System", StringComparison.Ordinal) || ns.StartsWith("System.", StringComparison.Ordinal));

    /// <summary>
    /// 是否集合类型：除字符串与字节数组之外的可枚举类型
    /// </summary>
    /// <param name="type">属性类型</param>
    /// <returns>是集合为真，这种属性不映射成列</returns>
    private static bool IsCollection(Type type)
        => type != typeof(string) && type != typeof(byte[]) && typeof(IEnumerable).IsAssignableFrom(type);
}
