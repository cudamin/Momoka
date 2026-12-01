namespace Momoka.Tests;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args is not [var shell, var root])
        {
            Console.Error.WriteLine("需要提供当前 x64 Release Shell DLL 和工作树根路径。");
            return 2;
        }
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        return MoviePilotSubscriptionHistoryViewTests.Run(shell, root);
    }
}
