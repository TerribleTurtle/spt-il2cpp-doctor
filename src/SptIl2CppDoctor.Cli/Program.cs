namespace SptIl2CppDoctor.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return CliRunner.Run(args, Console.Out, Console.Error);
    }
}
