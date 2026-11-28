using System.Data;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Dictatia.Api.Activities.Application;
using Dictatia.Api.Activities.Domain;
using Dictatia.Api.AssistantQueries.Application;
using Dictatia.Api.Customers.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class AssistantModuleBoundaryTests
{
    private const string AssistantNamespace = "Dictatia.Api.AssistantQueries";
    private const BindingFlags DeclaredMembers = BindingFlags.Public | BindingFlags.NonPublic |
        BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly Dictionary<ushort, OpCode> Opcodes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opcode => unchecked((ushort)opcode.Value));

    private static readonly Lazy<HashSet<Type>> PersistedTypes = new(() =>
    {
        var options = new DbContextOptionsBuilder<DictatiaDbContext>()
            .UseNpgsql("Host=localhost;Database=none;Username=x;Password=x").Options;
        using var db = new DictatiaDbContext(options);
        return db.Model.GetEntityTypes().Select(entity => entity.ClrType).ToHashSet();
    });

    [Fact]
    public void Assistant_queries_use_application_contracts_and_do_not_access_persistence()
    {
        var types = typeof(AssistantQueryService).Assembly.GetTypes()
            .Where(type => InNamespace(type, AssistantNamespace)).ToArray();
        Assert.NotEmpty(types);

        var violations = types.SelectMany(type => Violations(type)
            .Select(dependency => $"{type.FullName} -> {dependency.FullName}")).Order().ToArray();
        Assert.True(violations.Length == 0, "Assistant Queries must use owning-module application contracts:"
            + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData(nameof(ActivityQueryService.ListAsync))]
    [InlineData(nameof(ActivityQueryService.SearchAsync))]
    [InlineData(nameof(ActivityQueryService.FindCustomerIdsWithActivitySinceAsync))]
    public void Assistant_activity_reads_only_query_activity_owned_data(string operation)
    {
        var method = typeof(ActivityQueryService).GetMethod(operation)!;
        var stateMachine = method.GetCustomAttribute<AsyncStateMachineAttribute>();
        var references = MemberTypes(method).Concat(BodyTypes(method));
        if (stateMachine is not null)
            references = references.Concat(References(stateMachine.StateMachineType));

        var violations = references.SelectMany(ExpandType)
            .Where(type => IsForeignDomain(type, "Dictatia.Api.Activities")
                || IsRelationalAccess(type) || type == typeof(DatabaseFacade))
            .Distinct().Select(type => type.FullName).Order().ToArray();
        Assert.True(violations.Length == 0,
            $"Activities.{operation} must query Activity-owned data: {string.Join(", ", violations)}");
    }

    [Theory]
    [InlineData(typeof(DomainResult), typeof(Activity))]
    [InlineData(typeof(DirectTableAccess), typeof(DictatiaDbContext))]
    [InlineData(typeof(GenericSetAccess), typeof(Customer))]
    [InlineData(typeof(RelationalAccess), typeof(IDbConnection))]
    public void Detects_representative_regressions(Type consumer, Type prohibitedDependency) =>
        Assert.Contains(prohibitedDependency, Violations(consumer));

    [Theory]
    [InlineData("Activities")]
    [InlineData("AIProcessing")]
    [InlineData("AssistantQueries")]
    [InlineData("Calendar")]
    [InlineData("Commitments")]
    [InlineData("Contacts")]
    [InlineData("Customers")]
    [InlineData("DemoData")]
    [InlineData("Identity")]
    [InlineData("Maps")]
    [InlineData("Recordings")]
    [InlineData("Shared")]
    public void Mvp_module_respects_domain_and_persistence_ownership(string moduleName)
    {
        var module = $"Dictatia.Api.{moduleName}";
        var types = typeof(AssistantQueryService).Assembly.GetTypes()
            .Where(type => InNamespace(type, module) && OutermostType(type) != typeof(DictatiaDbContext)).ToArray();
        Assert.NotEmpty(types);

        var violations = types.SelectMany(type => ModuleViolations(type, module))
            .Distinct().Order().ToArray();
        Assert.True(violations.Length == 0,
            $"{moduleName} has boundary violations:{Environment.NewLine}{string.Join(Environment.NewLine, violations)}");
    }

    [Theory]
    [InlineData(typeof(DomainResult), "foreign domain", "Activity")]
    [InlineData(typeof(DirectTableAccess), "foreign table", "Activity")]
    [InlineData(typeof(GenericSetAccess), "foreign table", "Customer")]
    [InlineData(typeof(RelationalAccess), "relational access", "IDbConnection")]
    [InlineData(typeof(IdentityResult), "foreign domain", "ApplicationUser")]
    public void Module_rules_detect_domain_objects_and_storage_paths(Type consumer, string rule, string dependency) =>
        Assert.Contains(ModuleViolations(consumer, "Dictatia.Api.Calendar"),
            violation => violation.Contains(rule, StringComparison.Ordinal) && violation.EndsWith("." + dependency, StringComparison.Ordinal));

    private static IEnumerable<string> ModuleViolations(Type type, string module)
    {
        var consumer = OutermostType(type);

        var domainLayer = InNamespace(type, module + ".Domain");
        var applicationLayer = InNamespace(type, module + ".Application");
        var apiLayer = InNamespace(type, module + ".Api");
        var readOnlyCoordinator = module is "Dictatia.Api.AssistantQueries" or "Dictatia.Api.Calendar" or "Dictatia.Api.Maps";
        foreach (var dependency in References(type).SelectMany(ExpandType).Distinct())
        {
            var ef = InNamespace(dependency, "Microsoft.EntityFrameworkCore")
                || typeof(DbContext).IsAssignableFrom(dependency);
            if (dependency.IsGenericType && dependency.GetGenericTypeDefinition() == typeof(DbSet<>))
            {
                var entity = dependency.GenericTypeArguments.FirstOrDefault();
                if (entity is not null && IsForeignModuleType(entity, module))
                    yield return $"{consumer.FullName}: foreign table -> {entity.FullName}";
            }

            // Enums are vocabulary, and the shared domain contains value primitives rather than module-owned records.
            if (IsForeignDomain(dependency, module) && !dependency.IsEnum
                && !(dependency.IsValueType && InNamespace(dependency, "Dictatia.Api.Shared.Domain")))
                yield return $"{consumer.FullName}: foreign domain -> {dependency.FullName}";

            if ((readOnlyCoordinator || apiLayer || domainLayer) && (ef || IsRelationalAccess(dependency)))
                yield return $"{consumer.FullName}: relational access -> {dependency.FullName}";

            if (domainLayer && (InNamespace(dependency, "Microsoft.AspNetCore") ||
                InNamespace(dependency, module + ".Application") || InNamespace(dependency, module + ".Infrastructure")
                || InNamespace(dependency, module + ".Api")) ||
                applicationLayer && InNamespace(dependency, module + ".Api"))
                yield return $"{consumer.FullName}: outward layer dependency -> {dependency.FullName}";
        }
    }

    private static Type OutermostType(Type type)
    {
        while (type.DeclaringType is { } enclosing)
            type = enclosing;
        return type;
    }

    private static IEnumerable<Type> Violations(Type type) => References(type)
        .SelectMany(ExpandType).Where(IsProhibited).Distinct();

    private static bool IsProhibited(Type type) => IsForeignDomain(type, AssistantNamespace)
        || typeof(DbContext).IsAssignableFrom(type)
        || InNamespace(type, "Microsoft.EntityFrameworkCore")
        || IsRelationalAccess(type);

    private static bool IsForeignDomain(Type type, string module) =>
        IsForeignModuleType(type, module) &&
        (type.Namespace!.Split('.').Contains("Domain") || PersistedTypes.Value.Contains(type));

    private sealed class IdentityResult
    {
        public Task<ApplicationUser?> ResolveAsync() => throw new NotSupportedException();
    }

    private static bool IsForeignModuleType(Type type, string module) =>
        InNamespace(type, "Dictatia.Api") && !InNamespace(type, module);

    private static bool IsRelationalAccess(Type type) => typeof(IDbConnection).IsAssignableFrom(type)
        || typeof(IDbCommand).IsAssignableFrom(type) || InNamespace(type, "Npgsql");

    private static bool InNamespace(Type type, string ns) =>
        type.Namespace == ns || type.Namespace?.StartsWith(ns + ".", StringComparison.Ordinal) == true;

    private static IEnumerable<Type> ExpandType(Type type)
    {
        if (type.HasElementType)
        {
            foreach (var element in ExpandType(type.GetElementType()!))
                yield return element;
            yield break;
        }
        yield return type;
        foreach (var argument in type.GenericTypeArguments.SelectMany(ExpandType))
            yield return argument;
    }

    private static IEnumerable<Type> References(Type type)
    {
        if (type.BaseType is { } baseType) yield return baseType;
        foreach (var implemented in type.GetInterfaces()) yield return implemented;
        foreach (var field in type.GetFields(DeclaredMembers)) yield return field.FieldType;
        foreach (var constraints in type.GetGenericArguments().Where(argument => argument.IsGenericParameter)
            .SelectMany(argument => argument.GetGenericParameterConstraints()))
            yield return constraints;
        foreach (var method in type.GetMethods(DeclaredMembers).Cast<MethodBase>()
            .Concat(type.GetConstructors(DeclaredMembers)))
        {
            foreach (var signatureType in MemberTypes(method)) yield return signatureType;
            foreach (var dependency in BodyTypes(method)) yield return dependency;
        }
    }

    private static IEnumerable<Type> MemberTypes(MemberInfo member)
    {
        if (member is Type type)
        {
            yield return type;
            yield break;
        }
        if (member.DeclaringType is { } declaring) yield return declaring;
        if (member is FieldInfo field) yield return field.FieldType;
        if (member is not MethodBase method) yield break;
        foreach (var parameter in method.GetParameters()) yield return parameter.ParameterType;
        if (method is not MethodInfo info) yield break;
        yield return info.ReturnType;
        foreach (var argument in info.GetGenericArguments())
        {
            if (!argument.IsGenericParameter) yield return argument;
            else
                foreach (var constraint in argument.GetGenericParameterConstraints()) yield return constraint;
        }
    }

    private static IEnumerable<Type> BodyTypes(MethodBase method)
    {
        var body = method.GetMethodBody();
        if (body?.GetILAsByteArray() is not { } il) yield break;
        foreach (var local in body.LocalVariables) yield return local.LocalType;
        foreach (var clause in body.ExceptionHandlingClauses.Where(clause => clause.Flags == ExceptionHandlingClauseOptions.Clause))
            yield return clause.CatchType!;

        var typeArguments = method.DeclaringType!.GetGenericArguments();
        var methodArguments = method is MethodInfo info ? info.GetGenericArguments() : null;
        for (var offset = 0; offset < il.Length;)
        {
            ushort code = il[offset++];
            if (code == 0xfe) code = (ushort)(0xfe00 | il[offset++]);
            var operand = Opcodes[code].OperandType;
            if (operand is OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineTok or OperandType.InlineType)
            {
                var member = method.Module.ResolveMember(BitConverter.ToInt32(il, offset), typeArguments, methodArguments)!;
                foreach (var reference in MemberTypes(member)) yield return reference;
            }
            offset += operand switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, offset),
                _ => 4
            };
        }
    }

    private sealed class DomainResult
    {
        public Task<(IReadOnlyList<Activity> Items, int Total)> SearchAsync() => throw new NotSupportedException();
    }

    private sealed class DirectTableAccess
    {
        public int Count(IServiceProvider services) =>
            ((DictatiaDbContext)services.GetService(typeof(DictatiaDbContext))!).Activities.Count();
    }

    private sealed class GenericSetAccess
    {
        public int Count(DbContext db) => db.Set<Customer>().Count();
    }

    private sealed class RelationalAccess
    {
        public object? Read(object connection) => ((IDbConnection)connection).CreateCommand().ExecuteScalar();
    }
}
