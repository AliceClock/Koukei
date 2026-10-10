using System.Reflection;
using Koukei.Application.Services;
using Koukei.Data;

namespace Koukei.Application.Tests;

public sealed class BusPublicApiBoundaryTests
{
    [Fact]
    public void Public_bus_contract_does_not_expose_data_assembly_types()
    {
        var busAssembly = typeof(IMediaLibraryBus).Assembly;
        var dataAssembly = typeof(KoukeiDbContext).Assembly;
        var leaks = new List<string>();

        foreach (var type in busAssembly.GetExportedTypes())
        {
            Inspect(type.BaseType, $"{type.FullName} base type", dataAssembly, leaks);
            foreach (var contract in type.GetInterfaces())
            {
                Inspect(contract, $"{type.FullName} interface", dataAssembly, leaks);
            }

            foreach (var constructor in type.GetConstructors())
            {
                InspectParameters(constructor, dataAssembly, leaks);
            }

            foreach (var method in type.GetMethods(
                         BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static |
                         BindingFlags.DeclaredOnly))
            {
                Inspect(method.ReturnType, $"{type.FullName}.{method.Name} return", dataAssembly, leaks);
                InspectParameters(method, dataAssembly, leaks);
            }

            foreach (var property in type.GetProperties(
                         BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static |
                         BindingFlags.DeclaredOnly))
            {
                Inspect(property.PropertyType, $"{type.FullName}.{property.Name}", dataAssembly, leaks);
            }

            foreach (var field in type.GetFields(
                         BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static |
                         BindingFlags.DeclaredOnly))
            {
                Inspect(field.FieldType, $"{type.FullName}.{field.Name}", dataAssembly, leaks);
            }
        }

        Assert.Empty(leaks);
    }

    private static void InspectParameters(
        MethodBase method,
        Assembly dataAssembly,
        ICollection<string> leaks)
    {
        foreach (var parameter in method.GetParameters())
        {
            Inspect(
                parameter.ParameterType,
                $"{method.DeclaringType?.FullName}.{method.Name} parameter {parameter.Name}",
                dataAssembly,
                leaks);
        }
    }

    private static void Inspect(
        Type? type,
        string location,
        Assembly dataAssembly,
        ICollection<string> leaks)
    {
        if (type is null)
        {
            return;
        }

        if (type.Assembly == dataAssembly)
        {
            leaks.Add($"{location}: {type.FullName}");
        }

        if (type.HasElementType)
        {
            Inspect(type.GetElementType(), location, dataAssembly, leaks);
        }

        foreach (var argument in type.GetGenericArguments())
        {
            Inspect(argument, location, dataAssembly, leaks);
        }
    }
}
