using System.Reflection;
using Briosa.Server.Operations;
using Google.Protobuf.Reflection;

namespace Briosa.Server.Tests;

public sealed partial class ExactTargetEvidenceCrossCheckTests
{
    [Fact]
    public void EachRegisteredOutputHasADistinctFieldInItsRpcResult()
    {
        var methods = typeof(OperationError).Assembly.GetTypes()
            .Select(type => type.GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static))
            .Where(property => property?.PropertyType == typeof(ServiceDescriptor))
            .SelectMany(property => ((ServiceDescriptor)property!.GetValue(null)!).Methods)
            .ToDictionary(method => $"/{method.Service.FullName}/{method.Name}", StringComparer.Ordinal);
        var implementations = ImplementedOperations()
            .ToDictionary(operation => operation.Descriptor.OperationId, StringComparer.Ordinal);

        Assert.All(SpatialAnalyzerApi.Operations, operation =>
        {
            var result = methods[operation.FullyQualifiedMethod].OutputType;
            var outputs = implementations[operation.OperationId].OutputContracts;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var output in outputs)
            {
                Assert.True(names.Add(output.FieldName),
                    $"{operation.Rpc} repeats {output.FieldName} for {output.ArgumentName}.");
                Assert.True(ResolvesOutput(result, output.FieldName),
                    $"{operation.Rpc} cannot resolve {output.FieldName} in {result.FullName}.");
            }
        });
    }

    private static bool ResolvesOutput(MessageDescriptor result, string name)
    {
        // Bare names can identify a nested output. Dotted paths must start at the result.
        if (!name.Contains('.', StringComparison.Ordinal))
        {
            return ContainsOutput(result, name, []);
        }

        var message = result;
        foreach (var segment in name.Split('.'))
        {
            if (message?.FindFieldByName(segment) is not { } field ||
                message == result && field.Name == "execution")
            {
                return false;
            }

            message = field.FieldType == FieldType.Message ? field.MessageType : null;
        }

        return true;
    }

    private static bool ContainsOutput(MessageDescriptor message, string name, HashSet<MessageDescriptor> visited) =>
        visited.Add(message) && message.Fields.InDeclarationOrder().Any(field =>
            field.Name != "execution" && (field.Name == name ||
                field.FieldType == FieldType.Message && ContainsOutput(field.MessageType, name, visited)));
}
