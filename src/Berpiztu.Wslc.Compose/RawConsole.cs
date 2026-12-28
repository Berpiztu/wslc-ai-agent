using System.Runtime.InteropServices;
using System.Text;

namespace Berpiztu.Wslc.Compose;

/// <summary>
/// This console handed over to a command that runs elsewhere: every key goes
/// to it as it is pressed, Ctrl+C and the arrows among them, and nothing is
/// echoed or gathered into lines here, since the terminal at the other end
/// does it. Put back as it was when it is disposed of.
/// </summary>
internal sealed class RawConsole : IDisposable
{
    private const int StandardInput = -10;
    private const int StandardOutput = -11;

    // Of the input: Ctrl+C taken as a signal, lines, echo; and keys given as the sequences a terminal sends.
    private const uint ProcessedInput = 0x0001, LineInput = 0x0002, EchoInput = 0x0004, TerminalInput = 0x0200;

    // Of the output: sequences obeyed, and a new line that does not go back to the first column by itself.
    private const uint ProcessedOutput = 0x0001, TerminalOutput = 0x0004, NoAutoReturn = 0x0008;

    /// <summary>What the command's terminal may have asked of this one and not taken back: its ways of sending keys, focus and pastes, a hidden cursor, a colour.</summary>
    private const string AsItWas = "\e[?9001l\e[?1004l\e[?2004l\e[?25h\e[0m";

    private readonly nint _input = GetStdHandle(StandardInput);
    private readonly nint _output = GetStdHandle(StandardOutput);
    private readonly uint _inputMode;
    private readonly uint _outputMode;
    private readonly Encoder _utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetEncoder();
    private readonly char[] _keys = new char[1024];

    private RawConsole(uint inputMode, uint outputMode) => (_inputMode, _outputMode) = (inputMode, outputMode);

    /// <summary>The console, handed over; null when there is none at either end, it is too old to be, or this is not Windows.</summary>
    public static RawConsole? Open()
    {
        if (!OperatingSystem.IsWindows() || !GetConsoleMode(GetStdHandle(StandardInput), out var input) || !GetConsoleMode(GetStdHandle(StandardOutput), out var output))
        {
            return null;
        }

        var console = new RawConsole(input, output);
        if (SetConsoleMode(console._output, output | ProcessedOutput | TerminalOutput | NoAutoReturn)
            && SetConsoleMode(console._input, (input & ~(ProcessedInput | LineInput | EchoInput)) | TerminalInput))
        {
            return console;
        }

        console.Dispose();
        return null;
    }

    /// <summary>What was typed since the last reading, waited for, as UTF-8; empty when the console is gone.</summary>
    public byte[] Read()
    {
        while (ReadConsoleW(_input, _keys, (uint)_keys.Length, out var count, nint.Zero) && count > 0)
        {
            var bytes = new byte[Encoding.UTF8.GetMaxByteCount((int)count)];
            // Half of a character at the end is kept for the next reading.
            if (_utf8.GetBytes(_keys, 0, (int)count, bytes, 0, flush: false) is > 0 and var written)
            {
                return bytes[..written];
            }
        }

        return [];
    }

    public void Dispose()
    {
        Console.Out.Write(AsItWas);
        Console.Out.Flush();
        SetConsoleMode(_input, _inputMode);
        SetConsoleMode(_output, _outputMode);
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int stream);

    [DllImport("kernel32.dll")]
    private static extern bool GetConsoleMode(nint handle, out uint mode);

    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleMode(nint handle, uint mode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ReadConsoleW(nint handle, [Out] char[] buffer, uint length, out uint read, nint control);
}
