namespace Milvasoft.Milvaion.Sdk.Worker.Attributes;

/// <summary>
/// Tells the dashboard which editor to show for a job data property. The hint is written into the property's JSON schema
/// as <c>"x-milvaion-editor": { "kind": "sql", "dialect": "postgresql" }</c>; the job form then shows a code editor with
/// syntax highlighting for that field instead of leaving it to the raw job data JSON.
/// </summary>
/// <remarks>
/// The hint only changes how the field is edited. The value stays a plain string in the job data, so workers read it as before.
/// Usage:
/// <code>
/// [CodeEditor(EditorKinds.Sql, Dialect = "postgresql")]
/// public string Query { get; set; }
///
/// [CodeEditor(EditorKinds.Markdown)]
/// public string Prompt { get; set; }
/// </code>
/// </remarks>
/// <param name="kind">Editor kind. Use one of the <see cref="EditorKinds"/> constants. The value is lower-cased; a kind the dashboard
/// does not know falls back to a plain multi-line text editor.</param>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
public class CodeEditorAttribute(string kind) : Attribute
{
    /// <summary>
    /// Editor kind, one of the <see cref="EditorKinds"/> constants, such as <c>sql</c>, <c>json</c>, <c>yaml</c>, <c>python</c>, <c>shell</c> or <c>text</c>.
    /// </summary>
    public string Kind { get; } = string.IsNullOrWhiteSpace(kind) ? EditorKinds.Text : kind.Trim().ToLowerInvariant();

    /// <summary>
    /// Optional language dialect. For <c>sql</c>: <c>postgresql</c>, <c>mysql</c>, <c>mssql</c>, <c>sqlite</c>, <c>mariadb</c>, <c>plsql</c>
    /// (Oracle) or empty for standard SQL. Ignored by kinds that have no dialects.
    /// </summary>
    public string Dialect { get; set; }

    /// <summary>
    /// Lets the user pick the language in the editor, with <see cref="Kind"/> as the default. Use it for a field whose language
    /// depends on something else, such as a script written to the standard input of whichever command the job runs. The
    /// dashboard also reads a shebang on the first line (<c>#!/usr/bin/env python3</c>). The choice only changes highlighting.
    /// </summary>
    public bool Selectable { get; set; }
}

/// <summary>
/// Editor kinds the Milvaion dashboard knows for <see cref="CodeEditorAttribute"/>.
/// </summary>
public static class EditorKinds
{
    /// <summary>
    /// SQL editor with keyword completion. Combine with <see cref="CodeEditorAttribute.Dialect"/> for dialect-specific keywords.
    /// </summary>
    public const string Sql = "sql";

    /// <summary>
    /// JSON editor.
    /// </summary>
    public const string Json = "json";

    /// <summary>
    /// JavaScript editor.
    /// </summary>
    public const string JavaScript = "javascript";

    /// <summary>
    /// Markdown editor.
    /// </summary>
    public const string Markdown = "markdown";

    /// <summary>
    /// HTML editor.
    /// </summary>
    public const string Html = "html";

    /// <summary>
    /// YAML editor.
    /// </summary>
    public const string Yaml = "yaml";

    /// <summary>
    /// XML editor.
    /// </summary>
    public const string Xml = "xml";

    /// <summary>
    /// TOML editor.
    /// </summary>
    public const string Toml = "toml";

    /// <summary>
    /// INI / properties editor.
    /// </summary>
    public const string Ini = "ini";

    /// <summary>
    /// CSS editor.
    /// </summary>
    public const string Css = "css";

    /// <summary>
    /// TypeScript editor.
    /// </summary>
    public const string TypeScript = "typescript";

    /// <summary>
    /// Python editor.
    /// </summary>
    public const string Python = "python";

    /// <summary>
    /// Shell script editor (sh, bash).
    /// </summary>
    public const string Shell = "shell";

    /// <summary>
    /// PowerShell editor.
    /// </summary>
    public const string PowerShell = "powershell";

    /// <summary>
    /// C# editor.
    /// </summary>
    public const string CSharp = "csharp";

    /// <summary>
    /// Java editor.
    /// </summary>
    public const string Java = "java";

    /// <summary>
    /// Go editor.
    /// </summary>
    public const string Go = "go";

    /// <summary>
    /// Dockerfile editor.
    /// </summary>
    public const string Dockerfile = "dockerfile";

    /// <summary>
    /// Plain multi-line text editor without highlighting.
    /// </summary>
    public const string Text = "text";
}
