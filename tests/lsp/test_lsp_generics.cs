using System;
using System.Linq;
using System.Threading.Tasks;
using bhl.lsp;
using OmniSharp.Extensions.LanguageServer.Protocol;
using Xunit;

public class TestLSPGenerics : TestLSPShared, IDisposable
{
  string bhl1 = @"
  interface IUnit {
    func int Hp()
  }

  class Orc : IUnit {
    int hp
    func int Hp() { return this.hp }
  }

  func T create<T : new>(int num, T like) {
    return new T
  }

  func T weakest<T : IUnit>([]T units) {
    T best = units[0]
    foreach(T unit in units) {
      if(unit.Hp() < best.Hp()) {
        best = unit
      }
    }
    return best
  }

  func int pair<K, V>(K k, V v) {
    return 1
  }

  func sum(int a, int b) {
  }

  func int has<T, K : IUnit>(any v) {
    return v is T ? 1 : 0
  }

  class Pool<T : new> {
    T last
    func T Get(int num) { return new T }
  }

  func test([]Orc orcs) {
    Pool<Orc> pool = new Pool<Orc>()
    pool.Get(5)
    create<Orc>(1, weakest(orcs))
    create(2, orcs[0])
    sum(pair<int, Orc>(1, orcs[0]), 3)
    has<int, Orc>(orcs)
  }
  ";

  string bhl2 = @"
  import ""bhl1""

  func T foo<T : IUnit>(T item) {
    item.
  }

  func bar(Pool<Orc> arg) {
    arg.
  }
  ";

  TestLSPHost srv;
  DocumentUri uri1;
  DocumentUri uri2;

  public TestLSPGenerics()
  {
    srv = NewTestServer();
    CleanTestFiles();
    uri1 = MakeTestDocument("bhl1.bhl", bhl1);
    uri2 = MakeTestDocument("bhl2.bhl", bhl2);
  }

  public void Dispose()
  {
    srv.Dispose();
  }

  [Theory]
  [InlineData("reate<Orc>(1", "func T create<T : new>(int num,T like)")]
  [InlineData("eakest(orcs)", "func T weakest<T : IUnit>([]T units)")]
  [InlineData("IUnit>([]T", "interface IUnit")]
  [InlineData("ool<Orc> pool", "class Pool<T : new>")]
  [InlineData("et(5)", "func T Get(int num)")]
  [InlineData("as<int, Orc>(orcs", "func int has<T, K : IUnit>(any v)")]
  public async Task hover(string needle, string text)
  {
    await SendInit(srv);
    Assert.Equal(text, (await GetHover(srv, uri1, needle)).Contents.MarkupContent.Value);
  }

  [Theory]
  [InlineData("create<Orc>(", "func T create<T : new>(int num,T like)", 0)]
  [InlineData("create<Orc>(1,", "func T create<T : new>(int num,T like)", 1)]
  [InlineData("has<int, Orc>(", "func int has<T, K : IUnit>(any v)", 0)]
  [InlineData("pool.Get(", "func T Get(int num)", 0)]
  [InlineData("create(2,", "func T create<T : new>(int num,T like)", 1)]
  [InlineData("pair<int, Orc>(1,", "func int pair<K, V>(K k,V v)", 1)]
  [InlineData("sum(pair<int, Orc>(1, orcs[0])", "func void sum(int a,int b)", 0)]
  [InlineData("sum(pair<int, Orc>(1, orcs[0]),", "func void sum(int a,int b)", 1)]
  public async Task signature_help(string needle, string label, int active)
  {
    await SendInit(srv);
    var help = await GetSignatureHelp(srv, uri1, needle);
    Assert.Equal(label, help.Signatures.First().Label);
    Assert.Equal(active, help.ActiveParameter);
  }

  [Fact]
  public async Task completion_of_interface_constraint()
  {
    await SendInit(srv);
    var list = await GetMemberCompletionsInDoc(srv, uri2, "item.");
    Assert.Equal(new[] { "Hp" }, list.Items.Select(i => i.Label));
  }

  [Fact]
  public async Task completion_of_generic_class()
  {
    await SendInit(srv);
    var list = await GetMemberCompletionsInDoc(srv, uri2, "arg.");
    Assert.Equal(new[] { "Get", "last" }, list.Items.Select(i => i.Label).OrderBy(l => l));
  }

  [Theory]
  [InlineData("p() < best", "func int Hp()\n  }\n\n  class")]
  [InlineData("IUnit>([]T", "interface IUnit")]
  [InlineData("rc>(1, weakest", "class Orc")]
  [InlineData("ool<Orc> pool", "class Pool")]
  [InlineData("ool<Orc>()", "class Pool")]
  public async Task go_to(string needle, string target)
  {
    await SendInit(srv);
    var start = (await GoToDefinition(srv, uri1, needle)).First().Location.Range.Start;
    var expected = FindPos(bhl1, target).ToPosition();
    Assert.Equal((expected.Line, expected.Character), (start.Line, start.Character));
  }
}
