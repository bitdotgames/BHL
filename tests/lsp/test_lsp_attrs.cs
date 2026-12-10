using System;
using System.Linq;
using System.Threading.Tasks;
using bhl;
using bhl.lsp;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

public class TestLSPAttrs : TestLSPShared, IDisposable
{
  string bhl1 = @"
@export
func foo() {}

@ui.range(1, 2) //first
func bar() {}

@ui.range(3, 4) //second
func baz() {}
";

  TestLSPHost srv;
  DocumentUri uri;
  AttrSymbol range;

  public TestLSPAttrs()
  {
    var ts = new bhl.Types();
    ts.ns.Define(new AttrSymbol(new Origin(), "export"));
    ts.ns.Define(new FuncSymbolNative(new Origin(), "explode", Types.Void, null));
    range = new AttrSymbol(new Origin(), "range", ts.T("float"), ts.T("float"));
    ts.ns.Nest("ui").Define(range);

    srv = NewTestServer(ts);

    CleanTestFiles();

    uri = MakeTestDocument("bhl1.bhl", bhl1);
  }

  public void Dispose()
  {
    srv.Dispose();
  }

  [Fact]
  public async Task TestHover()
  {
    await SendInit(srv);

    Assert.Equal(
      new Hover() { Contents = new (new MarkupContent { Kind = MarkupKind.PlainText, Value = "@range(float,float)"})},
      await GetHover(srv, uri, "range(1, 2)")
    );
  }

  [Fact]
  public async Task TestGoToDefinition()
  {
    await SendInit(srv);

    var rsp = await GoToDefinition(srv, uri, "range(1, 2)");

    AssertContains(rsp.First().Location!.Uri.PathNormalized(), "test_lsp_attrs.cs");
    Assert.Equal(range.origin.source_range.FromAntlr2LspRange(), rsp.First().Location!.Range);
  }

  [Fact]
  public async Task TestFindReferences()
  {
    await SendInit(srv);

    var refs = await FindReferences(srv, uri, "range(1, 2)");

    var lines = refs.Where(l => l.Uri == uri).Select(l => l.Range.Start.Line).OrderBy(l => l).ToList();
    Assert.Equal(new [] { 4, 7 }, lines);
  }

  [Fact]
  public async Task TestSemanticTokens()
  {
    await SendInit(srv);

    var result =
      await srv.SendRequestAsync<SemanticTokensParams, SemanticTokens>(
        "textDocument/semanticTokens/full",
        new () { TextDocument = uri }
      );

    //'@' and 'export' as decorator(12), then 'func'(kw) and 'foo'(func, definition)
    Assert.Equal(new int[] {1,0,1,12,0, 0,1,6,12,0, 1,0,4,6,0, 0,5,3,1,2}, result.Data.Take(20));
    //'@', 'ui.range' as decorator, then the numbers
    Assert.Equal(new int[] {2,0,1,12,0, 0,1,8,12,0, 0,9,1,3,0, 0,3,1,3,0}, result.Data.Skip(20).Take(20));
  }

  [Fact]
  public async Task TestCompletion()
  {
    await SendInit(srv);

    //right after '@': attributes only, with their namespaces
    var all = await GetMemberCompletionsInDoc(srv, uri, "@");
    Assert.Equal(new [] { "export", "ui.range" }, all.Select(i => i.Label).OrderBy(l => l));

    //the namespace is typed already
    var in_ns = await GetMemberCompletionsInDoc(srv, uri, "@ui.");
    Assert.Equal(new [] { "range" }, in_ns.Select(i => i.Label));
    Assert.Equal("@range(float,float)", in_ns.First().Detail);

    //and they are not offered anywhere else
    var general = await GetCompletions(srv, uri);
    Assert.Contains(general, i => i.Label == "explode");
    Assert.DoesNotContain(general, i => i.Label == "export");
  }
}
