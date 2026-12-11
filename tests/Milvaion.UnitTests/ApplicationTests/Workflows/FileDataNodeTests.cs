using ClosedXML.Excel;
using FluentAssertions;
using Milvaion.Application.Workflows;
using Milvaion.Infrastructure.Services.Files;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Text;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

/// <summary>
/// The file data node: its checks, and reading and writing CSV, Excel and JSON.
/// </summary>
[Trait("Application Unit Tests", "File data node.")]
public class FileDataNodeTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private static WorkflowExpressionContext Context()
        => new(Guid.NewGuid(), _now.UtcDateTime, key => key == "load" ? new WorkflowStepData(WorkflowStepStatus.Completed, """{"rows": [{"a": 1}, {"a": 2}]}""") : null, "{}");

    private static WorkflowFileRequest Read(string format = "auto", bool hasHeader = true, string delimiter = null, int skipRows = 0, int maxRows = 1000, bool inferTypes = true, string sheet = null)
        => new() { Operation = "read", Format = format, HasHeader = hasHeader, Delimiter = delimiter, SkipRows = skipRows, MaxRows = maxRows, InferTypes = inferTypes, Sheet = sheet };

    private static TabularData ReadText(string text, WorkflowFileRequest request = null, string name = null)
        => TabularFiles.Read(Encoding.UTF8.GetBytes(text), name, request ?? Read());

    #region Checks

    [Theory]
    [InlineData("""{"operation":"copy"}""", "Config.operation")]
    [InlineData("""{"operation":"read"}""", "Config.file")]
    [InlineData("""{"operation":"read","file":"x","format":"xls"}""", "Config.format")]
    [InlineData("""{"operation":"read","file":"x","maxRows":20000}""", "Config.maxRows")]
    [InlineData("""{"operation":"read","file":"x","delimiter":";;"}""", "Config.delimiter")]
    [InlineData("""{"operation":"write"}""", "Config.rows")]
    [InlineData("""{"operation":"write","rows":"  "}""", "Config.rows")]
    [InlineData("""{"operation":"write","rows":"{{ input.rows }}","format":"pdf"}""", "Config.format")]
    public void Validate_ShouldRefuseAnIncompleteConfiguration(string config, string path)
        => FluentActions.Invoking(() => WorkflowFileNodes.Validate(JsonNode.Parse(config)!.AsObject())).Should().Throw<FormatException>().WithMessage($"{path}*");

    [Theory]
    [InlineData("""{"operation":"read","file":"{{ steps.download.result.ref }}","maxRows":"{{ input.n }}","delimiter":"tab"}""")]
    [InlineData("""{"operation":"write","rows":"{{ steps.read.result.rows }}","format":"xlsx","columns":["a","b"]}""")]
    public void Validate_ShouldAcceptAReadAndAWrite(string config)
        => FluentActions.Invoking(() => WorkflowFileNodes.Validate(JsonNode.Parse(config)!.AsObject())).Should().NotThrow();

    [Fact]
    public void CreateRequest_ShouldReadRowsWrittenAsJsonText_AndAFileGivenAsAnUploadResult()
    {
        var write = WorkflowFileNodes.CreateRequest(JsonNode.Parse("""{"operation":"write","rows":"[{\"a\":1}]","columns":"a, b"}""")!.AsObject(), Context(), _now);

        write.Rows.Should().BeOfType<JsonArray>().Which.Should().HaveCount(1);
        write.Columns.Should().Equal("a", "b");
        write.Format.Should().BeNull("a write picks its format from the file name, then CSV");

        var read = WorkflowFileNodes.CreateRequest(JsonNode.Parse("""{"operation":"read","file":{"ref":"milvaion://default/runs/0190f6b0-0000-7000-8000-000000000001/a.csv","name":"a.csv"}}""")!.AsObject(), Context(), _now);

        read.File.Should().StartWith("milvaion://");
        read.Format.Should().Be("auto");
        read.MaxRows.Should().Be(WorkflowFileNodes.DefaultMaxRows);

        WorkflowFileNodes.Read(WorkflowFileNodes.Serialize(read)).Should().BeEquivalentTo(read);
    }

    [Fact]
    public void CreateRequest_ShouldTakeTheRowsAnEarlierStepReturned()
        => WorkflowFileNodes.CreateRequest(JsonNode.Parse("""{"operation":"write","rows":"{{ steps.load.result.rows }}","fileName":"out.xlsx"}""")!.AsObject(), Context(), _now)
                            .Rows.Should().BeOfType<JsonArray>().Which.Should().HaveCount(2);

    [Fact]
    public void CreateRequest_ShouldRefuseRowsThatAreNotAList()
        => FluentActions.Invoking(() => WorkflowFileNodes.CreateRequest(JsonNode.Parse("""{"operation":"write","rows":"not json"}""")!.AsObject(), Context(), _now))
                        .Should().Throw<FormatException>().WithMessage("Config.rows*");

    #endregion

    #region CSV

    [Fact]
    public void Csv_ShouldReadQuotedCells_TypedValues_AndKeepIdsAsText()
    {
        var data = ReadText("id,name,amount,active,note\r\n007,\"Doe, Jane\",12.50,true,\"says \"\"hi\"\"\nand bye\"\r\n8,Ali,-3,FALSE,\r\n");

        data.Format.Should().Be("csv");
        data.Columns.Should().Equal("id", "name", "amount", "active", "note");
        data.Rows.Should().HaveCount(2);

        var first = data.Rows[0];

        first["id"]!.GetValue<string>().Should().Be("007", "a leading zero marks an id, not a number");
        first["name"]!.GetValue<string>().Should().Be("Doe, Jane");
        first["amount"]!.GetValue<decimal>().Should().Be(12.5m);
        first["active"]!.GetValue<bool>().Should().BeTrue();
        first["note"]!.GetValue<string>().Should().Be("says \"hi\"\nand bye");

        data.Rows[1]["active"]!.GetValue<bool>().Should().BeFalse();
        data.Rows[1]["note"].Should().BeNull();
    }

    [Theory]
    [InlineData("a;b\n1;2", "b")]
    [InlineData("a\tb\n1\t2", "b")]
    [InlineData("a|b\n1|2", "b")]
    public void Csv_ShouldFindTheSeparatorFromTheFirstLine(string text, string secondColumn)
        => ReadText(text).Columns.Should().Equal("a", secondColumn);

    [Fact]
    public void Csv_ShouldNameEmptyAndRepeatedColumns_SkipRowsAndReadWithoutAHeader()
    {
        ReadText("x,,x\n1,2,3").Columns.Should().Equal("x", "column2", "x_2");

        var skipped = ReadText("Report of May\n\nname,qty\npen,2", Read(skipRows: 2));

        skipped.Columns.Should().Equal("name", "qty");
        skipped.Rows.Should().ContainSingle().Which["qty"]!.GetValue<decimal>().Should().Be(2);

        var noHeader = ReadText("pen,2\nink,3", Read(hasHeader: false, inferTypes: false));

        noHeader.Columns.Should().Equal("column1", "column2");
        noHeader.Rows[1]["column2"]!.GetValue<string>().Should().Be("3");
    }

    [Fact]
    public void Csv_ShouldReadTurkishTextSavedByExcel()
    {
        // Excel in Turkish saves CSV as Windows-1254 without a BOM.
        var bytes = CodePagesEncoding(1254).GetBytes("şehir;nüfus\nİzmir;4400000\n");

        var data = TabularFiles.Read(bytes, "cities.csv", Read());

        data.Columns.Should().Equal("şehir", "nüfus");
        data.Rows.Single()["şehir"]!.GetValue<string>().Should().Be("İzmir");
    }

    [Fact]
    public void Csv_Write_ShouldQuoteWhereNeeded_AndReadBackTheSame()
    {
        var rows = JsonNode.Parse("""[{"name":"Doe, Jane","note":"a \"b\"","qty":2},{"name":"Ali","extra":true}]""")!.AsArray();

        var (content, columns) = TabularFiles.Write(rows, "csv", new WorkflowFileRequest { Operation = "write" });

        columns.Should().Equal("name", "note", "qty", "extra");
        content.Take(3).Should().Equal(0xEF, 0xBB, 0xBF);

        var back = TabularFiles.Read(content, "x.csv", Read());

        back.Rows[0]["name"]!.GetValue<string>().Should().Be("Doe, Jane");
        back.Rows[0]["note"]!.GetValue<string>().Should().Be("a \"b\"");
        back.Rows[1]["extra"]!.GetValue<bool>().Should().BeTrue();
        back.Rows[1]["qty"].Should().BeNull();
    }

    #endregion

    #region Excel

    [Fact]
    public void Excel_ShouldRoundTripTypedCells_InTheNamedSheet()
    {
        var rows = JsonNode.Parse("""[{"sku":"A-1","price":9.99,"stock":3,"live":true},{"sku":"B-2","price":120,"live":false}]""")!.AsArray();

        var (content, _) = TabularFiles.Write(rows, "xlsx", new WorkflowFileRequest { Operation = "write", Sheet = "Products", Columns = ["sku", "price", "live"] });

        var data = TabularFiles.Read(content, "products.xlsx", Read());

        data.Format.Should().Be("xlsx");
        data.Sheet.Should().Be("Products");
        data.Columns.Should().Equal("sku", "price", "live");
        data.Rows.Should().HaveCount(2);
        data.Rows[0]["price"]!.GetValue<decimal>().Should().Be(9.99m);
        data.Rows[1]["live"]!.GetValue<bool>().Should().BeFalse();
        data.Rows[0].ContainsKey("stock").Should().BeFalse("only the columns asked for are written");
    }

    [Fact]
    public void Excel_ShouldPickASheetByNameOrNumber_ReadDates_AndNameTheSheetsWhenOneIsMissing()
    {
        using var workbook = new XLWorkbook();

        workbook.AddWorksheet("Cover").Cell(1, 1).Value = "Monthly report";

        var data = workbook.AddWorksheet("Data");

        data.Cell(1, 1).Value = "day";
        data.Cell(1, 2).Value = "total";
        data.Cell(2, 1).Value = new DateTime(2026, 12, 1);
        data.Cell(2, 2).Value = 42;

        using var stream = new MemoryStream();

        workbook.SaveAs(stream);

        var content = stream.ToArray();

        var byName = TabularFiles.Read(content, null, Read(sheet: "Data"));

        byName.Format.Should().Be("xlsx", "the content of an xlsx is recognised without a name");
        byName.Sheets.Should().Equal("Cover", "Data");
        byName.Rows.Single()["day"]!.GetValue<string>().Should().Be("2026-12-01");

        TabularFiles.Read(content, null, Read(sheet: "2")).Rows.Single()["total"]!.GetValue<decimal>().Should().Be(42);

        FluentActions.Invoking(() => TabularFiles.Read(content, null, Read(sheet: "Sales"))).Should().Throw<FormatException>().WithMessage("*Cover, Data*");
    }

    [Fact]
    public void Excel_ShouldRefuseAnOldXlsFile()
        => FluentActions.Invoking(() => TabularFiles.Read([1, 2, 3], "old.xls", Read())).Should().Throw<FormatException>().WithMessage("*.xls*");

    #endregion

    #region JSON and limits

    [Fact]
    public void Json_ShouldReadAListOrAListInsideAnObject()
    {
        ReadText("""[{"a":1},{"b":2}]""").Columns.Should().Equal("a", "b");

        var wrapped = ReadText("""{"total":2,"items":[{"a":1},{"a":2}]}""");

        wrapped.Format.Should().Be("json");
        wrapped.Rows.Should().HaveCount(2);

        ReadText("[1,2]").Rows[1]["value"]!.GetValue<int>().Should().Be(2);
    }

    [Fact]
    public void Read_ShouldStopAtMaxRows_AndBeforeTheResultGetsTooLargeToRead()
    {
        var csv = new StringBuilder("n,text\n");

        for (var i = 0; i < 3000; i++)
            csv.Append(i).Append(',').Append(new string('x', 500)).Append('\n');

        var limited = ReadText(csv.ToString(), Read(maxRows: 10));

        limited.Rows.Should().HaveCount(10);
        limited.TotalRows.Should().Be(3000);
        limited.Truncated.Should().BeTrue();

        var large = ReadText(csv.ToString(), Read(maxRows: 10_000));

        large.Rows.Count.Should().BeLessThan(3000, "3000 rows of 500 characters are larger than a result later steps can read");
        large.Rows.Sum(r => r.ToJsonString().Length).Should().BeLessThanOrEqualTo(WorkflowFileNodes.MaxResultBytes);
        large.Truncated.Should().BeTrue();
    }

    #endregion

    private static Encoding CodePagesEncoding(int codePage)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        return Encoding.GetEncoding(codePage);
    }
}
