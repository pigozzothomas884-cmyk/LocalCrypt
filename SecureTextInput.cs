using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace LocalCrypt;

internal static class SecureTextInput
{
    private const uint WmGetText = 0x000D;
    private const uint WmGetTextLength = 0x000E;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    public static byte[] ReadUtf8AndClear(TextBox textBox, out int characterCount, bool trim = false)
    {
        ArgumentNullException.ThrowIfNull(textBox);
        characterCount = 0;

        var length = checked((int)SendMessage(textBox.Handle, WmGetTextLength, IntPtr.Zero, IntPtr.Zero));
        if (length <= 0)
        {
            textBox.Clear();
            return Array.Empty<byte>();
        }

        var characters = new char[length + 1];
        var pin = GCHandle.Alloc(characters, GCHandleType.Pinned);
        try
        {
            var written = checked((int)SendMessage(
                textBox.Handle,
                WmGetText,
                new IntPtr(characters.Length),
                pin.AddrOfPinnedObject()));

            var start = 0;
            var end = Math.Min(written, length);
            if (trim)
            {
                while (start < end && char.IsWhiteSpace(characters[start]))
                    start++;
                while (end > start && char.IsWhiteSpace(characters[end - 1]))
                    end--;
            }

            characterCount = end - start;
            return Encoding.UTF8.GetBytes(characters, start, characterCount);
        }
        finally
        {
            Array.Clear(characters, 0, characters.Length);
            pin.Free();
            textBox.Clear();
        }
    }
}
