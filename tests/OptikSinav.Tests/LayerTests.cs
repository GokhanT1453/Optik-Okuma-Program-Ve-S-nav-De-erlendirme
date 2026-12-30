using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using OptikSinav.BLL;
using OptikSinav.DAL;
using OptikSinav.Entities;
using OptikSinav.Helpers;
using OptikSinav.UI.Controllers;

namespace OptikSinav.Tests;

/// <summary>
/// Katman kuralları: UI → BLL → DAL → Entities. Helpers'ı UI ve BLL kullanır. Kural bozulursa derleme çoğunlukla zaten durur;
/// bu testler bir proje dosyasına eklenen başvuruyu ve dışarı açılan sorguları yakalar.
/// </summary>
public class LayerTests
{
    private static readonly Assembly Entities = typeof(Exam).Assembly, Helpers = typeof(AppRoles).Assembly, Dal = typeof(ApplicationDbContext).Assembly,
        Bll = typeof(ExamService).Assembly, Ui = typeof(AppController).Assembly;

    private static List<string> References(Assembly assembly) => [.. assembly.GetReferencedAssemblies().Select(a => a.Name!)];

    private static List<string> OwnReferences(Assembly assembly) => [.. References(assembly).Where(n => n.StartsWith("OptikSinav.")).Order()];

    [Fact]
    public void Each_layer_uses_only_the_layers_below_it()
    {
        Assert.Empty(OwnReferences(Entities));
        Assert.Empty(OwnReferences(Helpers));
        Assert.Equal(["OptikSinav.Entities"], OwnReferences(Dal));
        Assert.Equal(["OptikSinav.DAL", "OptikSinav.Entities", "OptikSinav.Helpers", "OptikSinav.Omr"], OwnReferences(Bll));
        Assert.Equal(["OptikSinav.BLL", "OptikSinav.Client", "OptikSinav.Entities", "OptikSinav.Helpers", "OptikSinav.Omr"], OwnReferences(Ui));
    }

    [Fact]
    public void Screens_do_not_reach_the_database() =>
        Assert.DoesNotContain(References(Ui), n => n.Contains("EntityFrameworkCore") || n.Contains("Sqlite") || n.Contains("SqlClient"));

    [Fact]
    public void Business_does_not_know_about_web_pages() =>
        Assert.DoesNotContain(References(Bll), n => n.StartsWith("Microsoft.AspNetCore.") && n != "Microsoft.AspNetCore.Identity.EntityFrameworkCore");

    /// <summary>Sorgu dışarı verilirse çağıran onu değiştirebilir ve yetki sınırı servisin dışına taşar.</summary>
    [Fact]
    public void Business_returns_results_not_queries()
    {
        var open = Bll.GetExportedTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType).Any(t => typeof(IQueryable).IsAssignableFrom(t)))
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}");
        Assert.Empty(open);
    }

    [Fact]
    public void Every_service_is_registered()
    {
        var registered = new ServiceCollection().AddOptikSinavServices("Sqlite", "Data Source=:memory:").Select(d => d.ServiceType).ToHashSet();
        var services = Bll.GetExportedTypes().Where(t => t is { IsClass: true, IsAbstract: false } && (t.Name.EndsWith("Service") || t.Name.EndsWith("Store"))).ToList();
        Assert.True(services.Count > 20);
        Assert.Empty(services.Where(t => !registered.Contains(t)).Select(t => t.Name));
    }
}
