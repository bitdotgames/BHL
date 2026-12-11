using System;
using System.Linq;
using System.Threading.Tasks;
using OmniSharp.Extensions.LanguageServer.Protocol;
using Xunit;

public class TestLSPCtor : TestLSPShared, IDisposable
{
  string bhl1 = @"
  class Unit {
    int hp

    func Unit(int hp, string name = """") { //decl1
      this.hp = hp
    }

    func Unit(string s) { //decl2
    }

    func int Get() { return this.hp }
  }

  class Boss : Unit {
    func Boss() {
      base(1000) //basecall
    }
  }

  func test()
  {
    var u = new Unit(42) //use1
    var s = new Unit(""a"") //use2
    var b = new Boss //use3
    u.Get()
  }

  func test_open()
  {
    var u = new Unit(1,
  }
  ";

  TestLSPHost srv;
  DocumentUri uri;

  public TestLSPCtor()
  {
    srv = NewTestServer();
    CleanTestFiles();
    uri = MakeTestDocument("bhl1.bhl", bhl1);
  }

  public void Dispose() { srv.Dispose(); }

  [Fact]
  public async Task class_refs_and_rename_include_ctors()
  {
    await SendInit(srv);

    var lines = new[] { 1, 4, 8, 14, 22, 23, 30 };
    Assert.Equal(lines, (await FindReferences(srv, uri, "nit {")).Select(l => l.Range.Start.Line).OrderBy(l => l));
    Assert.Equal(lines, FlattenEdits(await RenameSymbol(srv, uri, "nit {", "Mob")).Select(e => e.sl));
  }

  [Fact]
  public async Task signature_help_for_new()
  {
    await SendInit(srv);

    var result = await GetSignatureHelp(srv, uri, "new Unit(1,");
    Assert.Equal("func Unit(int hp,string name)", result.Signatures.First().Label);
    Assert.Equal(1, result.ActiveParameter);
  }

  [Fact]
  public async Task go_to_definition_leads_to_picked_ctor()
  {
    await SendInit(srv);

    Assert.Equal(4, (await GoToDefinition(srv, uri, "nit(42) //use1")).First().Location.Range.Start.Line);
    Assert.Equal(8, (await GoToDefinition(srv, uri, "nit(\"a\") //use2")).First().Location.Range.Start.Line);
    Assert.Equal(4, (await GoToDefinition(srv, uri, "ase(1000)")).First().Location.Range.Start.Line);
    //no (..), so it's the class
    Assert.Equal(14, (await GoToDefinition(srv, uri, "oss //use3")).First().Location.Range.Start.Line);
  }

  [Fact]
  public async Task ctor_is_not_a_member_in_completions()
  {
    await SendInit(srv);

    var labels = (await GetMemberCompletionsInDoc(srv, uri, " u.")).Items.Select(i => i.Label).ToList();
    Assert.Contains("Get", labels);
    Assert.DoesNotContain("new", labels);
  }
}
