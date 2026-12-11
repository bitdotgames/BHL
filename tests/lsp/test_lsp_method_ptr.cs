using System;
using System.Linq;
using System.Threading.Tasks;
using OmniSharp.Extensions.LanguageServer.Protocol;
using Xunit;

public class TestLSPMethodPtr : TestLSPShared, IDisposable
{
  string bhl1 = @"
  class Unit {
    int hp

    func void Hit(int dmg) { //decl Hit
      this.hp = this.hp - dmg
    }

    func int Twice(int v) { return v * 2 } //decl Twice int
    func string Twice(string s) { return s + s } //decl Twice str

    func func void(int) Me() {
      return this.Hit //use this
    }
  }

  func test()
  {
    Unit u = {}
    func void(int) hit = u.Hit //use1
    hit(10) //call hit
    func string(string) tw = u.Twice //use2
    u.Hit(1) //direct
  }

  func test_open()
  {
    Unit u = {}
    func void(int) hit = u.Hit
    hit(
  }
  ";

  TestLSPHost srv;
  DocumentUri uri;

  public TestLSPMethodPtr()
  {
    srv = NewTestServer();
    CleanTestFiles();
    uri = MakeTestDocument("bhl1.bhl", bhl1);
  }

  public void Dispose() { srv.Dispose(); }

  [Fact]
  public async Task method_taken_as_value_is_its_reference()
  {
    await SendInit(srv);

    Assert.Equal("func void Hit(int dmg)", (await GetHover(srv, uri, "it //use1")).Contents.MarkupContent.Value);
    Assert.Equal(4, (await GoToDefinition(srv, uri, "it //use this")).First().Location.Range.Start.Line);

    var lines = new[] { 4, 12, 19, 22, 28 };
    Assert.Equal(lines, (await FindReferences(srv, uri, "it(int dmg)")).Select(l => l.Range.Start.Line).OrderBy(l => l));
    Assert.Equal(lines, FlattenEdits(await RenameSymbol(srv, uri, "it(int dmg)", "Strike")).Select(e => e.sl));
  }

  [Fact]
  public async Task overload_is_the_one_of_expected_type()
  {
    await SendInit(srv);

    Assert.Equal("func string Twice(string s)", (await GetHover(srv, uri, "wice //use2")).Contents.MarkupContent.Value);
    Assert.Equal(9, (await GoToDefinition(srv, uri, "wice //use2")).First().Location.Range.Start.Line);
  }
}
