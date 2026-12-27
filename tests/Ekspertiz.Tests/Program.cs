using System.Reflection;
using Xunit;

namespace Ekspertiz.Tests;

public static class Program
{
    public static async Task<int> Main()
    {
        Console.WriteLine("=== Ekspertiz Faz A Kabul Testleri Çalıştırılıyor ===");
        var testTypes = typeof(PhaseAAcceptanceTests).Assembly
            .GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract);

        var passed = 0;
        var failed = 0;

        foreach (var type in testTypes)
        {
            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.GetCustomAttribute<FactAttribute>() is not null)
                .ToList();

            foreach (var method in methods)
            {
                var instance = Activator.CreateInstance(type);
                try
                {
                    var result = method.Invoke(instance, null);
                    if (result is Task task)
                    {
                        await task.ConfigureAwait(false);
                    }

                    passed++;
                    Console.WriteLine($"  [GEÇTİ] {type.Name}.{method.Name}");
                }
                catch (TargetInvocationException tie)
                {
                    failed++;
                    Console.WriteLine($"  [HATA]  {type.Name}.{method.Name} -> {tie.InnerException?.Message ?? tie.Message}");
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.WriteLine($"  [HATA]  {type.Name}.{method.Name} -> {ex.Message}");
                }
            }
        }

        Console.WriteLine($"=== Sonuç: {passed} geçti, {failed} başarısız ===");
        return failed == 0 ? 0 : 1;
    }
}
