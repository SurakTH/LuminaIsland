using System.Collections.ObjectModel;
using LuminaIsland.Models;

namespace LuminaIsland.Services;

public sealed class ClipboardHistoryService
{
    private const int MaxItems = 15;
    private bool _suppressNext;
    private bool _attached;

    public ObservableCollection<ClipboardEntry> Items { get; } = [];

    public void Attach(IntPtr hwnd)
    {
        if (_attached || hwnd == IntPtr.Zero) return;
        _attached = NativeInterop.AddClipboardFormatListener(hwnd);
    }

    public void Detach(IntPtr hwnd)
    {
        if (!_attached || hwnd == IntPtr.Zero) return;
        NativeInterop.RemoveClipboardFormatListener(hwnd);
        _attached = false;
    }

    public void OnClipboardUpdate()
    {
        if (_suppressNext)
        {
            _suppressNext = false;
            return;
        }

        try
        {
            if (!System.Windows.Clipboard.ContainsText()) return;
            string text = System.Windows.Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(text)) return;

            var existing = Items.FirstOrDefault(x => x.FullText == text);
            if (existing != null)
            {
                Items.Remove(existing);
            }

            Items.Insert(0, new ClipboardEntry(text, DateTime.Now));
            while (Items.Count > MaxItems)
            {
                Items.RemoveAt(Items.Count - 1);
            }
        }
        catch
        {
            // Ignore transient CLIPBRD_E_CANT_OPEN locks
        }
    }

    public void CopyItem(string text)
    {
        try
        {
            _suppressNext = true;
            System.Windows.Clipboard.SetText(text);
        }
        catch
        {
            _suppressNext = false;
        }
    }

    public void Clear() => Items.Clear();
}
