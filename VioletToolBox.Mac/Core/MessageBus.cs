using System;
using System.Collections.Concurrent;
using System.Linq;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 轻量消息总线，参考 AutumnBox IMessageBus / MessageBusImpl：
/// 订阅者异常被隔离，不影响发布方与其他订阅者；按消息键分发，避免 UI 与管理器直接耦合。
/// </summary>
public static class MessageBus
{
    public const string DeviceChanged = "device.changed";
    public const string ThemeChanged = "theme.changed";
    public const string LanguageChanged = "language.changed";

    private static readonly ConcurrentDictionary<string, ConcurrentBag<Delegate>> Subscribers = new(StringComparer.Ordinal);

    public static void Subscribe<T>(string topic, Action<T> handler)
    {
        if (string.IsNullOrWhiteSpace(topic) || handler is null) return;
        Subscribers.GetOrAdd(topic, _ => new ConcurrentBag<Delegate>()).Add(handler);
    }

    public static void Unsubscribe<T>(string topic, Action<T> handler)
    {
        if (string.IsNullOrWhiteSpace(topic) || handler is null) return;
        if (!Subscribers.TryGetValue(topic, out var bag)) return;
        // ConcurrentBag 不支持删除，重建不含该委托的快照
        var remaining = bag.Where(d => !ReferenceEquals(d, handler)).ToArray();
        Subscribers[topic] = new ConcurrentBag<Delegate>(remaining);
    }

    public static void Publish<T>(string topic, T payload)
    {
        if (!Subscribers.TryGetValue(topic, out var bag)) return;
        foreach (var sub in bag.ToArray())
        {
            if (sub is Action<T> typed)
            {
                try { typed(payload); }
                catch { /* 单个订阅者异常不阻断其他订阅者与发布方 */ }
            }
        }
    }

    public static int SubscriberCount(string topic)
        => Subscribers.TryGetValue(topic, out var bag) ? bag.Count : 0;

    public static string SelfTest()
    {
        const string topic = "selftest.topic";
        var hits = 0;
        Action<int> good = _ => hits++;
        Action<int> bad = _ => throw new InvalidOperationException("订阅者异常应被隔离");
        Subscribe(topic, good);
        Subscribe(topic, bad);
        Publish(topic, 42);
        if (hits != 1) throw new InvalidOperationException("消息总线分发或异常隔离自测失败");
        Unsubscribe(topic, bad);
        Publish(topic, 43);
        if (hits != 2 || SubscriberCount(topic) != 1)
            throw new InvalidOperationException("消息总线退订自测失败");
        Unsubscribe(topic, good);
        if (SubscriberCount(topic) != 0) throw new InvalidOperationException("消息总线清理失败");
        return "消息总线自测通过：按主题分发/异常隔离/退订";
    }
}
