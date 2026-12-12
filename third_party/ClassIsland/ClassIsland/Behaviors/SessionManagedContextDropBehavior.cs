using Avalonia.Xaml.Interactions.DragAndDrop;

namespace ClassIsland.Behaviors;

public sealed class SessionManagedContextDropBehavior : ManagedContextDropBehavior
{
    private bool _subscribed;

    protected override void OnAttachedToVisualTree()
    {
        if (_subscribed)
            return;

        base.OnAttachedToVisualTree();
        _subscribed = true;
    }

    protected override void OnDetachedFromVisualTree()
    {
        if (!_subscribed)
            return;

        _subscribed = false;
        base.OnDetachedFromVisualTree();
    }

    protected override void OnDetaching()
    {
        // A styled behavior can be replaced before its control leaves the visual tree.
        // Release the process-wide drag subscriptions while the associated control is still available.
        OnDetachedFromVisualTree();
        base.OnDetaching();
    }
}
