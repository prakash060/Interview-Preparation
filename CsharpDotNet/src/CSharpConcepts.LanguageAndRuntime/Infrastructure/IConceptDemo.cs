namespace CSharpConcepts.LanguageAndRuntime.Infrastructure;

/// <summary>
/// Every concept in this project exposes one runnable demo so it can be
/// executed from the interactive menu in Program.cs.
/// </summary>
public interface IConceptDemo
{
    string Category { get; }

    string Title { get; }

    Task RunAsync(CancellationToken cancellationToken = default);
}

/// <summary>Small helper so every demo prints consistently formatted output.</summary>
public static class DemoConsole
{
    public static void Header(string text)
    {
        Console.WriteLine();
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine(new string('=', 90));
        Console.WriteLine($"  {text}");
        Console.WriteLine(new string('=', 90));
        Console.ResetColor();
    }

    public static void Section(string text)
    {
        Console.WriteLine();
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"--- {text} ---");
        Console.ResetColor();
    }

    public static void Info(string text) => Console.WriteLine($"  {text}");

    public static void Note(string text)
    {
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine($"  NOTE: {text}");
        Console.ResetColor();
    }

    public static void Warn(string text)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"  WARNING: {text}");
        Console.ResetColor();
    }
}
