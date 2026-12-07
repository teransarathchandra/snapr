namespace Snapr.App.Dialogs;

/// <summary>Counts overlapping "hide" requests: hides on the first, shows again after the last token is disposed.</summary>
public sealed class SuppressCount(Action hide, Action show)
{
    int _count;

    public IDisposable Enter()
    {
        if (_count == 0) hide();   // count only after a successful hide, so a throw can't leave it stuck at 1
        _count++;
        return new Token(this);
    }

    sealed class Token(SuppressCount owner) : IDisposable
    {
        bool _done;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            if (--owner._count == 0) owner._show();
        }
    }

    readonly Action _show = show;
}
