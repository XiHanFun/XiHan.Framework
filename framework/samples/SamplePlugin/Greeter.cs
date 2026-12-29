// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace SamplePlugin;

/// <summary>
/// 插件私有服务
/// </summary>
public sealed class Greeter
{
    /// <summary>
    /// 已问候的次数
    /// </summary>
    private int _greetings;

    /// <summary>
    /// 已问候的次数
    /// </summary>
    public int Greetings => _greetings;

    /// <summary>
    /// 问候指定对象并计数
    /// </summary>
    /// <param name="name">问候的对象</param>
    /// <returns>问候语</returns>
    public string Greet(string name)
    {
        _greetings++;
        return $"Hello from plugin, {name}!";
    }
}
