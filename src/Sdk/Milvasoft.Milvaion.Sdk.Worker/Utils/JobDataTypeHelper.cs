using Milvasoft.Core.Helpers;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Milvasoft.Milvaion.Sdk.Worker.Utils;

/// <summary>
/// Helper class to extract job data type information from job implementations.
/// Used during auto-discovery to send job data schema to scheduler.
/// </summary>
public static class JobDataTypeHelper
{
    // Only the 1-arg interfaces whose type argument is the job data; the 1-arg result interfaces carry the result type
    private static readonly Type[] _genericJobInterfaces =
    [
        typeof(IJob<>),
        typeof(IAsyncJob<>)
    ];

    // 1-arg result-only interfaces: IJobWithResult<TResult>, IAsyncJobWithResult<TResult>
    private static readonly Type[] _resultOnlyJobInterfaces =
    [
        typeof(IJobWithResult<>),
        typeof(IAsyncJobWithResult<>)
    ];

    // 2-arg data+result interfaces: IJobWithResult<TData, TResult>, IAsyncJobWithResult<TData, TResult>
    private static readonly Type[] _dataAndResultJobInterfaces =
    [
        typeof(IJobWithResult<,>),
        typeof(IAsyncJobWithResult<,>)
    ];

    /// <summary>
    /// Dynamic enum values storage. Key is configuration key, value is list of allowed values.
    /// Populated at startup from worker configuration.
    /// </summary>
    private static readonly Dictionary<string, List<string>> _dynamicEnumValues = [];

    /// <summary>
    /// JSON schema keyword that carries the editor hint of a property marked with <see cref="CodeEditorAttribute"/>.
    /// Its value is an object: <c>{ "kind": "sql", "dialect": "postgresql" }</c>, where <c>dialect</c> is optional and
    /// <c>"selectable": true</c> is added when the user may pick the language.
    /// </summary>
    public const string EditorHintKeyword = "x-milvaion-editor";

    /// <summary>
    /// JSON schema keyword at the root of a job data schema that names the dashboard form, from <see cref="JobDataFormAttribute"/>.
    /// </summary>
    public const string FormHintKeyword = "x-milvaion-form";

    /// <summary>
    /// JSON schema keyword of a property marked with <see cref="FileInputAttribute"/>: an object, <c>{ "accept": ".csv", "maxSizeMb": 50 }</c>
    /// (both optional). The dashboard shows a file picker that writes the uploaded file's <c>milvaion://</c> ref.
    /// </summary>
    public const string FileHintKeyword = "x-milvaion-file";

    // Guards against unreasonably deep object graphs; cycles are caught separately
    private const int _maxSchemaDepth = 16;

    /// <summary>
    /// Registers dynamic enum values for a configuration key.
    /// These values will be injected into the JSON schema for properties marked with [DynamicEnum].
    /// </summary>
    /// <param name="configurationKey">Configuration key (e.g., "SqlExecutorConfig:Connections")</param>
    /// <param name="values">List of allowed values</param>
    public static void RegisterDynamicEnumValues(string configurationKey, IEnumerable<string> values) => _dynamicEnumValues[configurationKey] = [.. values];

    /// <summary>
    /// Gets registered dynamic enum values for a configuration key.
    /// </summary>
    public static IReadOnlyList<string> GetDynamicEnumValues(string configurationKey) => _dynamicEnumValues.TryGetValue(configurationKey, out var values) ? values : [];

    /// <summary>
    /// Gets the JobData type from a job type if it implements a generic job interface.
    /// </summary>
    /// <param name="jobType">The job implementation type</param>
    /// <returns>The JobData type, or null if the job doesn't use typed JobData</returns>
    public static Type GetJobDataType(Type jobType)
    {
        var interfaces = jobType.GetInterfaces();

        foreach (var iface in interfaces)
        {
            if (!iface.IsGenericType)
                continue;

            var genericDef = iface.GetGenericTypeDefinition();

            // Check 2-arg interfaces first: IJobWithResult<TData, TResult> / IAsyncJobWithResult<TData, TResult>
            // Data is at index 0
            if (_dataAndResultJobInterfaces.Contains(genericDef))
            {
                return iface.GetGenericArguments()[0];
            }

            // Then check 1-arg interfaces: IJob<TData> / IAsyncJob<TData>
            if (_genericJobInterfaces.Contains(genericDef))
            {
                return iface.GetGenericArguments()[0];
            }
        }

        return null;
    }

    /// <summary>
    /// Generates a JSON schema representation of the JobData type.
    /// This schema can be sent to the scheduler and displayed in the UI.
    /// </summary>
    /// <param name="jobDataType">The JobData type to generate schema for</param>
    /// <returns>A dictionary representing the JSON schema</returns>
    public static Dictionary<string, object> GenerateSchema(Type jobDataType)
    {
        if (jobDataType == null)
            return null;

        var schema = new Dictionary<string, object>
        {
            ["$schema"] = "http://json-schema.org/draft-07/schema#",
            ["type"] = "object",
            ["title"] = jobDataType.Name,
            ["properties"] = GenerateProperties(jobDataType, [jobDataType]),
            ["required"] = GetRequiredProperties(jobDataType)
        };

        var formName = jobDataType.GetCustomAttribute<JobDataFormAttribute>()?.Name;

        if (!string.IsNullOrWhiteSpace(formName))
            schema[FormHintKeyword] = formName;

        return schema;
    }

    /// <summary>
    /// Generates a JSON schema string for the JobData type.
    /// </summary>
    /// <param name="jobDataType">The JobData type</param>
    /// <returns>JSON schema as string, or null if no JobData type</returns>
    public static string GenerateSchemaJson(Type jobDataType)
    {
        var schema = GenerateSchema(jobDataType);

        if (schema == null)
            return null;

        return JsonSerializer.Serialize(schema, ConstantJsonOptions.WriteNotIntendedAndIgnoreNulls);
    }

    /// <summary>
    /// Gets the result type from a job type if it implements a result-producing interface.
    /// Checks 2-arg interfaces (IJobWithResult&lt;TData, TResult&gt;) first, then 1-arg (IJobWithResult&lt;TResult&gt;).
    /// </summary>
    /// <param name="jobType">The job implementation type</param>
    /// <returns>The result type, or null if the job does not produce a typed result</returns>
    public static Type GetJobResultType(Type jobType)
    {
        var interfaces = jobType.GetInterfaces();

        // Check 2-arg interfaces first: IJobWithResult<TData, TResult> / IAsyncJobWithResult<TData, TResult>
        // Result is at index 1
        foreach (var iface in interfaces)
        {
            if (!iface.IsGenericType)
                continue;

            if (_dataAndResultJobInterfaces.Contains(iface.GetGenericTypeDefinition()))
                return iface.GetGenericArguments()[1];
        }

        // Then 1-arg interfaces: IJobWithResult<TResult> / IAsyncJobWithResult<TResult>
        // Result is at index 0
        foreach (var iface in interfaces)
        {
            if (!iface.IsGenericType)
                continue;

            if (_resultOnlyJobInterfaces.Contains(iface.GetGenericTypeDefinition()))
                return iface.GetGenericArguments()[0];
        }

        return null;
    }

    /// <summary>
    /// Gets job data information for a job type including type name and schema.
    /// Also populates result schema fields when the job produces a typed result.
    /// </summary>
    /// <param name="jobType">The job implementation type</param>
    /// <returns>Job data info or null if the job has neither typed JobData nor a typed result</returns>
    public static JobDataInfo GetJobDataInfo(Type jobType)
    {
        var jobDataType = GetJobDataType(jobType);
        var jobResultType = GetJobResultType(jobType);

        if (jobDataType == null && jobResultType == null)
            return null;

        return new JobDataInfo
        {
            TypeName = jobDataType?.FullName,
            TypeShortName = jobDataType?.Name,
            Schema = GenerateSchema(jobDataType),
            SchemaJson = GenerateSchemaJson(jobDataType),
            ResultTypeName = jobResultType?.FullName,
            ResultTypeShortName = jobResultType?.Name,
            ResultSchema = GenerateSchema(jobResultType),
            ResultSchemaJson = GenerateSchemaJson(jobResultType),
        };
    }

    /// <param name="type">The type whose properties are described</param>
    /// <param name="typesInProgress">Types on the current path, so that a self-referencing type ends instead of overflowing the stack</param>
    private static Dictionary<string, object> GenerateProperties(Type type, HashSet<Type> typesInProgress)
    {
        var properties = new Dictionary<string, object>();

        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanWrite)
                continue;

            if (prop.GetIndexParameters().Length > 0)
                continue;

            var propType = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;

            // Get JSON property name
            var jsonPropertyName = prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? ToCamelCase(prop.Name);

            var propSchema = DescribeType(propType, typesInProgress);

            // Handle dynamic enums (values from configuration)
            var dynamicEnumAttr = prop.GetCustomAttribute<DynamicEnumAttribute>();

            if (dynamicEnumAttr != null)
            {
                var dynamicValues = GetDynamicEnumValues(dynamicEnumAttr.ConfigurationKey);

                if (!dynamicValues.IsNullOrEmpty())
                    propSchema["enum"] = dynamicValues;
            }

            // Editor hint for the dashboard (code editor for SQL, JSON, Markdown...)
            var editorAttr = prop.GetCustomAttribute<CodeEditorAttribute>();

            if (editorAttr != null)
            {
                var editor = new Dictionary<string, object> { ["kind"] = editorAttr.Kind };

                if (!string.IsNullOrWhiteSpace(editorAttr.Dialect))
                    editor["dialect"] = editorAttr.Dialect.Trim().ToLowerInvariant();

                if (editorAttr.Selectable)
                    editor["selectable"] = true;

                propSchema[EditorHintKeyword] = editor;
            }

            // File picker for a property that holds milvaion:// refs
            var fileAttr = prop.GetCustomAttribute<FileInputAttribute>();

            if (fileAttr != null)
            {
                var file = new Dictionary<string, object>();

                if (!string.IsNullOrWhiteSpace(fileAttr.Accept))
                    file["accept"] = fileAttr.Accept.Trim();

                if (fileAttr.MaxSizeMb > 0)
                    file["maxSizeMb"] = fileAttr.MaxSizeMb;

                propSchema[FileHintKeyword] = file;
            }

            // Get description from XML comments or attributes if available
            var descAttr = prop.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>();

            if (descAttr != null)
                propSchema["description"] = descAttr.Description;

            // Check for required attribute
            var requiredAttr = prop.GetCustomAttribute<System.ComponentModel.DataAnnotations.RequiredAttribute>();

            if (requiredAttr != null)
                propSchema["required"] = true;

            // Default value
            var defaultValue = GetDefaultValue(prop);

            if (defaultValue != null)
                propSchema["default"] = defaultValue;

            properties[jsonPropertyName] = propSchema;
        }

        return properties;
    }

    /// <summary>
    /// Describes a type as a JSON schema fragment: its type and format, the names of an enum, the items of a list, the
    /// properties of a class, and the value type of a dictionary (<c>additionalProperties</c>). <see cref="object"/> gets no
    /// type, because any JSON value is accepted.
    /// </summary>
    private static Dictionary<string, object> DescribeType(Type type, HashSet<Type> typesInProgress)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        var schema = new Dictionary<string, object>();

        if (type == typeof(object) || type == typeof(System.Text.Json.JsonElement) || type == typeof(System.Text.Json.Nodes.JsonNode))
            return schema;

        if (TryGetDictionaryValueType(type, out var valueType))
        {
            schema["type"] = "object";
            schema["additionalProperties"] = DescribeType(valueType, typesInProgress);

            return schema;
        }

        schema["type"] = GetJsonType(type);

        var format = GetJsonFormat(type);

        if (format != null)
            schema["format"] = format;

        if (type.IsEnum)
            schema["enum"] = Enum.GetNames(type);

        if (IsArrayOrList(type))
        {
            schema["items"] = DescribeType(GetElementType(type), typesInProgress);

            return schema;
        }

        if (IsComplexType(type) && !type.IsEnum)
        {
            schema["type"] = "object";

            if (typesInProgress.Count < _maxSchemaDepth && typesInProgress.Add(type))
            {
                schema["properties"] = GenerateProperties(type, typesInProgress);

                var required = GetRequiredProperties(type);

                if (required.Count > 0)
                    schema["required"] = required;

                typesInProgress.Remove(type);
            }
        }

        return schema;
    }

    private static bool TryGetDictionaryValueType(Type type, out Type valueType)
    {
        valueType = null;

        var dictionary = type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Dictionary<,>) || type.GetGenericTypeDefinition() == typeof(IDictionary<,>) || type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>))
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));

        if (dictionary == null || dictionary.GetGenericArguments()[0] != typeof(string))
            return false;

        valueType = dictionary.GetGenericArguments()[1];

        return true;
    }

    private static List<string> GetRequiredProperties(Type type)
    {
        var required = new List<string>();

        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            // Check for required attribute
            if (prop.GetCustomAttribute<System.ComponentModel.DataAnnotations.RequiredAttribute>() != null)
            {
                var jsonPropertyName = prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? ToCamelCase(prop.Name);

                required.Add(jsonPropertyName);
            }

            // Check if it's a non-nullable reference type (C# 8+)
            var nullabilityContext = new NullabilityInfoContext();
            var nullabilityInfo = nullabilityContext.Create(prop);

            if (nullabilityInfo.WriteState == NullabilityState.NotNull && !prop.PropertyType.IsValueType)
            {
                var jsonPropertyName = prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? ToCamelCase(prop.Name);

                if (!required.Contains(jsonPropertyName))
                    required.Add(jsonPropertyName);
            }
        }

        return required;
    }

    private static string GetJsonType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        if (type == typeof(string) || type == typeof(char) || type == typeof(Guid))
            return "string";

        if (type == typeof(bool))
            return "boolean";

        if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) ||
            type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte))
            return "integer";

        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
            return "number";

        if (IsArrayOrList(type))
            return "array";

        if (type.IsEnum)
            return "string";

        if (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly))
            return "string";

        if (type == typeof(TimeSpan) || type == typeof(TimeOnly))
            return "string";

        return "object";
    }

    private static string GetJsonFormat(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        if (type == typeof(DateTime) || type == typeof(DateTimeOffset))
            return "date-time";

        if (type == typeof(DateOnly))
            return "date";

        if (type == typeof(TimeOnly) || type == typeof(TimeSpan))
            return "time";

        if (type == typeof(Guid))
            return "uuid";

        if (type.Name.Contains("Email", StringComparison.OrdinalIgnoreCase))
            return "email";

        if (type.Name.Contains("Uri", StringComparison.OrdinalIgnoreCase) || type == typeof(Uri))
            return "uri";

        return null;
    }

    private static bool IsArrayOrList(Type type) => type.IsArray || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)) ||
        (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IList<>)) ||
        (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)) ||
        (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ICollection<>));

    private static Type GetElementType(Type type)
    {
        if (type.IsArray)
            return type.GetElementType();

        if (type.IsGenericType)
            return type.GetGenericArguments()[0];

        return typeof(object);
    }

    private static bool IsComplexType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        return !type.IsPrimitive && type != typeof(string) && type != typeof(decimal) &&
               type != typeof(DateTime) && type != typeof(DateTimeOffset) && type != typeof(Guid) &&
               type != typeof(TimeSpan) && type != typeof(DateOnly) && type != typeof(TimeOnly) &&
               !IsArrayOrList(type);
    }

    private static object GetDefaultValue(PropertyInfo prop)
    {
        var defaultAttr = prop.GetCustomAttribute<System.ComponentModel.DefaultValueAttribute>();
        var value = defaultAttr?.Value;

        // The schema lists enum values by name, so the default is written by name too: [DefaultValue(Priority.High)]
        // and [DefaultValue(2)] both become "High" instead of a number the form cannot match.
        var enumType = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;

        if (value != null && enumType.IsEnum && value is not string)
        {
            try
            {
                var enumValue = Enum.ToObject(enumType, value);

                return Enum.GetName(enumType, enumValue) ?? enumValue.ToString();
            }
            catch (ArgumentException)
            {
                return value;
            }
        }

        return value;
    }

    private static string ToCamelCase(string str)
    {
        if (string.IsNullOrEmpty(str))
            return str;

        return char.ToLowerInvariant(str[0]) + str[1..];
    }
}

/// <summary>
/// Contains job data type information and schema.
/// Also carries result schema when the job produces a typed result.
/// </summary>
public class JobDataInfo
{
    /// <summary>
    /// Full type name of the JobData class.
    /// </summary>
    public string TypeName { get; set; }

    /// <summary>
    /// Short type name of the JobData class.
    /// </summary>
    public string TypeShortName { get; set; }

    /// <summary>
    /// JSON Schema as dictionary.
    /// </summary>
    public Dictionary<string, object> Schema { get; set; }

    /// <summary>
    /// JSON Schema as string.
    /// </summary>
    public string SchemaJson { get; set; }

    /// <summary>
    /// Full type name of the result class (null when job has no typed result).
    /// </summary>
    public string ResultTypeName { get; set; }

    /// <summary>
    /// Short type name of the result class.
    /// </summary>
    public string ResultTypeShortName { get; set; }

    /// <summary>
    /// JSON Schema of the result type as dictionary.
    /// </summary>
    public Dictionary<string, object> ResultSchema { get; set; }

    /// <summary>
    /// JSON Schema of the result type as string.
    /// </summary>
    public string ResultSchemaJson { get; set; }
}
