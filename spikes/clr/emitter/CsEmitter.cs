using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using bhl;

namespace bhl.spike.clr
{

// A first slice of a CLR backend: walks the same typed AST ModuleCompiler walks and writes C#
// instead of bytecode. Scalar functions, control flow and calls only - enough to run real
// scripts from the suite and compare against the VM, not enough to be a backend.
//
// Expressions are built on a stack because the AST is shaped for a stack machine: a node's
// children push their C# text, the node pops and combines.
public class CsEmitter : AST_Visitor
{
  public class NotSupported : Exception
  {
    public NotSupported(string what) : base("CLR spike doesn't do " + what) {}
  }

  StringBuilder _out = new StringBuilder();
  Stack<string> _exprs = new Stack<string>();
  int _indent;
  bool _in_coro;
  bool _in_method;
  bool _in_subclass;
  int _tmp;
  //NOTE: 'continue' lands before a for's increment, not at the condition the way C#'s does,
  //      so each loop gets a label and a real continue is a goto to it
  Stack<string> _cont_labels = new Stack<string>();
  //NOTE: null for a loop emitted as a real C# loop, a label for a flattened one
  Stack<string> _break_labels = new Stack<string>();
  //NOTE: the lowest defer id declared inside the current loop - leaving it by break or
  //      continue has to run those, the way breaking out of a try runs its finally
  Stack<int> _defer_floors = new Stack<int>();

  //NOTE: the coro func currently being emitted as a pooled state machine class, see EmitCoroSM
  CoroSM _sm;
  //NOTE: decided up front for the whole module so a call site can name the callee's class and
  //      step it without going through IEnumerator - mutual recursion needs it before emission
  Dictionary<FuncSymbolScript, string> _sm_cls = new Dictionary<FuncSymbolScript, string>();
  //NOTE: so a call site can reach a default the declaration couldn't express in C#
  Dictionary<FuncSymbolScript, AST_FuncDecl> _decls =
    new Dictionary<FuncSymbolScript, AST_FuncDecl>();
  //shortcut: every module lands in one class, so two modules declaring the same func name
  //          collide - the later one is renamed. Upgrade to a class per module and the name
  //          can stay as it is
  //NOTE: the class being emitted, so a static method of it is called without its own name
  ClassSymbol _cls_sym;
  //NOTE: the one class every module's funcs end up in, needed to name a global func from
  //      inside a class whose own member is named the same
  string _outer_cls = "BhlScript";
  //NOTE: a module level initializer is emitted into the class body, where a local is not a
  //      thing - whatever it needs has to be a static of its own
  bool _in_body;
  Dictionary<FuncSymbolScript, string> _fn_names =
    new Dictionary<FuncSymbolScript, string>();
  HashSet<string> _fn_taken = new HashSet<string>();
  //NOTE: a generated class is written at the func decl's level, not wherever emission is
  int _cls_indent;
  //NOTE: every native the module calls, resolved once by __BindNatives at startup
  Dictionary<FuncSymbolNative, string> _natives = new Dictionary<FuncSymbolNative, string>();
  //NOTE: every type a typeof() names, resolved the same way
  Dictionary<string, string> _typerefs = new Dictionary<string, string>();
  Dictionary<string, IType> _typeref_types = new Dictionary<string, IType>();
  //NOTE: what each BHL symbol is in C#, see NativeManifest - without one, a native call has
  //      to go through the VM's stack instead
  NativeManifest _manifest;
  //NOTE: the class currently being emitted, so a coro method's frame can type its __this
  string _cls_name;
  //NOTE: a plain func's locals that a coro lambda captures by reference - they live in a
  //      holder object both the func and the lambda's frame point at, since there's no frame
  //      to reach through and the lambda may outlive the call
  Dictionary<Symbol, string> _held = new Dictionary<Symbol, string>();
  //NOTE: captured by reference, but nothing ever writes it again - so a copy says the same
  //      thing and the holder it would have needed isn't allocated
  HashSet<Symbol> _copyable = new HashSet<Symbol>();
  //NOTE: a plain lambda's captured symbols are its own, so inside its body they have to be
  //      pointed at whatever the enclosing scope calls them - a C# closure can reach a local
  //      but not a name that was never declared
  Dictionary<Symbol, string> _aliases = new Dictionary<Symbol, string>();
  //NOTE: anywhere the name already means something - this frame, one above it, a holder or a
  //      lambda's alias. Only a name that means nothing yet is being declared
  string DeclareLocal(Symbol vs)
  {
    string n;
    if(_locals.TryGetValue(vs, out n))
      return n;

    n = "v_" + Ident(vs.name);
    for(int i = 2; !_local_names.Add(n); ++i)
      n = "v_" + Ident(vs.name) + "__" + i;
    _locals[vs] = n;
    return n;
  }

  bool Known(Symbol s)
  {
    if(_aliases.ContainsKey(s) || _held.ContainsKey(s) || _locals.ContainsKey(s))
      return true;
    for(var sm = _sm; sm != null; sm = sm.parent)
      if(sm.names.ContainsKey(s))
        return true;
    return false;
  }

  //NOTE: a plain func's locals, by symbol - two sibling scopes may both declare 'i' and they
  //      are different variables, which one C# method body can't say twice. A lowered foreach
  //      never declares its temporaries either, so the first write to an unseen one declares
  //      it here
  Dictionary<Symbol, string> _locals = new Dictionary<Symbol, string>();
  HashSet<string> _local_names = new HashSet<string>();
  //NOTE: a defer body is emitted into __Defers, a method of its own, so control can't leave
  //      the frame from inside one
  bool _in_defer;
  //NOTE: a plain lambda's body is its own function - its return is a return, not a jump to
  //      the enclosing frame's exit, and its loops are its own
  bool _in_plain_lambda;
  string _holder;
  //NOTE: what the func being emitted returns, so a return knows how many values to take
  IType _ret_type;
  string _held_cls;

  class CoroSM
  {
    public string cls;
    //NOTE: what the func returns, so the exit value is only cleared when a path could reach
    //      the exit without setting it
    public IType ret_type;
    public List<string> fields = new List<string>();
    public List<string> resets = new List<string>();
    public List<string> children = new List<string>();
    public List<string> resume = new List<string>();
    public Dictionary<Symbol, string> names = new Dictionary<Symbol, string>();
    public HashSet<string> taken = new HashSet<string>();
    public int states;
    //shortcut: a bitmask, so 32 defers per coro func, upgrade to a list if one ever has more
    public List<string> defers = new List<string>();
    public bool has_defers;
    //NOTE: set for a paral branch - its enclosing frame, reached through the __p field
    public CoroSM parent;
    //NOTE: only the func's own frame carries the "a branch asked to return" flag
    public bool needs_req;
    //NOTE: set for a coro method's frame - it keeps the instance in __this
    public bool has_this;
    //NOTE: a paral branch's return is the enclosing func's, a lambda's is its own
    public bool own_return;
    //NOTE: set when the double channel can't carry what the func returns - several values,
    //      an object, a string - so it rides on the frame in a field of its own
    public string ret_typed;
    //NOTE: the holder class it reaches the enclosing func's captured locals through
    public string holder_cls;
    //NOTE: whether it reaches an enclosing frame at all - a lambda capturing only by copy
    //      doesn't, which is what lets one be made in a plain func and outlive the call
    public bool has_parent_ref;
  }

  //NOTE: generated classes for paral branches and coro lambdas, written out next to the func
  //      they belong to
  List<string> _pending = new List<string>();

  const string RT = "bhl.spike.clr.BhlRuntime";

  //NOTE: Frames lowers a coro func the way the VM does - a pooled frame with an instruction
  //      pointer. Async writes the CoroLite a hand would: 'async Coro', await, Paral, Defer
  public enum Style { Frames, Async }

  Style _style = Style.Frames;

  //NOTE: set for a func the async style cannot say - it falls back to a frame, which can
  bool _force_frames;

  //NOTE: a branch cannot leave the method it is written in, so a break or a return past the
  //      paral raises a flag the code after it reads - the same way a frame uses __brk/__req
  class ParalEscape
  {
    public string brk;
    public string req;
    public string val;
  }

  //NOTE: null for a lambda written inside a branch - its own returns are its own
  Stack<ParalEscape> _paral_esc = new Stack<ParalEscape>();

  ParalEscape Escaping()
  {
    return _paral_esc.Count > 0 && _break_labels.Count == 0 ? _paral_esc.Peek() : null;
  }

  //NOTE: and everything such a func calls, since a frame steps a frame - an async coro is
  //      a CoroLite node, which it has no way to drive
  HashSet<FuncSymbolScript> _frames_funcs = new HashSet<FuncSymbolScript>();

  void PlanFramesFallback()
  {
    var todo = new Stack<FuncSymbolScript>();
    foreach(var kv in _decls)
    {
      if(NeedsFrames(kv.Value))
      {
        if(_frames_funcs.Add(kv.Key))
          todo.Push(kv.Key);
      }
    }

    while(todo.Count > 0)
    {
      var fs = todo.Pop();
      if(!_decls.TryGetValue(fs, out var ast))
        continue;
      foreach(var callee in CoroCallees(ast))
      {
        if(_frames_funcs.Add(callee))
          todo.Push(callee);
      }
    }
  }

  static IEnumerable<FuncSymbolScript> CoroCallees(IAST n)
  {
    if(n is AST_Call c && c.symbol is FuncSymbolScript fs &&
       fs.attribs.HasFlag(FuncAttrib.Coro))
      yield return fs;

    if(n is AST_Tree t)
    {
      foreach(var ch in t.children)
      {
        foreach(var r in CoroCallees(ch))
          yield return r;
      }
    }
  }

  bool Async { get { return _style == Style.Async && !_force_frames; } }

  //NOTE: nothing needs one any more - a branch that breaks or returns past the paral says
  //      so through a flag, which is what a frame did with __brk and __req
  static bool NeedsFrames(IAST n)
  {
    return false;
  }

  public static string Emit(AST_Module ast, string class_name = "BhlScript", Namespace ns = null,
    NativeManifest manifest = null, bool vm_seam = false, Style style = Style.Frames)
  {
    return Emit(new[] { (ast, ns) }, class_name, manifest, vm_seam, style);
  }

  //shortcut: every module lands in one class, so imports need no qualification but two modules
  //          may not share a name, upgrade to a class per module when they must
  public static string Emit(IEnumerable<(AST_Module ast, Namespace ns)> modules,
    string class_name = "BhlScript", NativeManifest manifest = null, bool vm_seam = false,
    Style style = Style.Frames)
  {
    var e = new CsEmitter();
    e._outer_cls = class_name;
    e._manifest = manifest;
    e._vm_seam = vm_seam;
    e._style = style;

    foreach(var m in modules)
      e.PlanCoroSMs(m.ast);

    if(style == Style.Async)
      e.PlanFramesFallback();

    //NOTE: the body is emitted first because only then is the set of natives it calls known
    e._indent = 1;
    foreach(var m in modules)
    {
      //NOTE: an interface is only a symbol, it has no AST node of its own
      if(m.ns != null)
        e.EmitInterfaces(m.ns);
      e.Visit(m.ast);
    }
    //NOTE: a module's 'static func init()' is called when the module loads, which on this
    //      side is the first touch of the class
    var inits = new List<string>();
    foreach(var m in modules)
    {
      var fs = m.ns?.Resolve("init") as FuncSymbolScript;
      if(fs != null && fs.scope == m.ns && fs.attribs.HasFlag(FuncAttrib.Static))
        inits.Add(e.FnName(fs));
    }

    string body = e._out.ToString();

    //NOTE: a class captured into a buffer and never placed would leave the generated code
    //      missing a type, which is a compile error rather than a wrong program - but it is
    //      the emitter's mistake either way, so it says so here
    if(e._pending.Count > 0)
      throw new NotSupported(e._pending.Count + " generated class(es) nobody placed");

    e._out = new StringBuilder();
    e._indent = 0;
    //NOTE: generated code, and a project that promotes warnings to errors would reject it
    //      over an unreferenced label or an unreachable statement the lowering leaves behind
    //NOTE: 1998 is a coro func that never yields - legal in BHL, and the async style says
    //      so with a method that has no await in it
    e.Line("#pragma warning disable 162, 164, 219, 1522, 1998");
    e.Line("using System;");
    e.Line("using System.Collections.Generic;");
    //NOTE: partial so a module left in BHL can have its funcs supplied by hand
    e.Line("public static partial class " + class_name);
    e.Line("{");
    ++e._indent;
    e.EmitNativeBindings();

    if(inits.Count > 0)
    {
      e.Line("static " + class_name + "()");
      e.Line("{");
      ++e._indent;
      foreach(var n in inits)
        e.Line(n + "();");
      --e._indent;
      e.Line("}");
    }

    e._out.Append(body);
    --e._indent;
    e.Line("}");
    return e._out.ToString();
  }

  //NOTE: resolved once rather than per call - the host passes the same Types the module was
  //      compiled against, so the symbols are the very ones the VM would have called
  void EmitNativeBindings()
  {
    //NOTE: with nothing to resolve the generated code needs nothing from bhl at all - no
    //      method taking a Types, so the output stands on BhlRuntime alone
    if(_natives.Count == 0 && _typerefs.Count == 0)
      return;

    foreach(var kv in _natives)
      Line("public static bhl.FuncSymbolNative " + kv.Value + ";");
    foreach(var kv in _typerefs)
      Line("public static bhl.IType " + kv.Value + ";");

    //NOTE: the namespace is the module's own, which links its imports - a native of an
    //      imported module lives there and nowhere in the host's Types
    Line("public static void __BindNatives(bhl.Types ts, bhl.Namespace ns = null)");
    Line("{");
    ++_indent;
    foreach(var kv in _natives)
      Line(kv.Value + " = " + RT + ".Natives.Resolve(ts, \"" + kv.Key.GetFullTypePath() + "\", ns);");
    foreach(var kv in _typerefs)
      Line(kv.Value + " = " + TypeExprOf(_typeref_types[kv.Key], kv.Key) + ";");
    --_indent;
    Line("}");
  }

  string NativeField(FuncSymbolNative nfs)
  {
    string f;
    if(!_natives.TryGetValue(nfs, out f))
    {
      f = "__n" + _natives.Count;
      _natives[nfs] = f;
    }
    return f;
  }

  //NOTE: the stack carries doubles and strings, so anything else would need its IType spelled
  //      out in generated code - that's the next slice
  static string PushOf(IType t)
  {
    if(t == Types.Any) return "PushVal";
    if(t == Types.Type) return "PushType";
    //NOTE: an enum is a number on the stack, declared in BHL or bound from C# alike
    if(t is EnumSymbolNative || t is EnumSymbolScript) return "PushInt";
    if(t == Types.Int) return "PushInt";
    if(t == Types.Float) return "PushFlt";
    if(t == Types.String) return "PushStr";
    if(t == Types.Bool) return "PushBool";
    return null;
  }

  static string PopOf(IType t)
  {
    if(t == Types.Any) return "PopVal";
    if(t is EnumSymbolNative || t is EnumSymbolScript) return "PopNum";
    if(t == Types.Int || t == Types.Float) return "PopNum";
    if(t == Types.String) return "PopStr";
    if(t == Types.Bool) return "PopBool";
    return null;
  }

  //NOTE: anything else goes through the stack as an object, which needs the BHL type to tag
  //      the Val with - the same resolved type symbol typeof() uses
  string TypeRef(IType t)
  {
    string path = ScopeExtensions.GetFullTypePath(t).ToString();

    string f;
    if(!_typerefs.TryGetValue(path, out f))
    {
      f = "__t" + _typerefs.Count;
      _typerefs[path] = f;
      _typeref_types[path] = t;
    }
    return f;
  }

  //NOTE: an array or a func signature is no symbol in any namespace - it is made, not found,
  //      the same way the module's own type refs are
  string TypeExprOf(IType t, string path)
  {
    if(t is ArrayTypeSymbol arr)
      return "bhl.ScopeExtensions.TArr(ts, bhl.ScopeExtensions.T(ts, " +
        TypeExprOf(arr.item_type.Get(), null) + ")).Get()";

    if(t is MapTypeSymbol map)
      return "bhl.ScopeExtensions.TMap(ts, bhl.ScopeExtensions.T(ts, " +
        TypeExprOf(map.key_type.Get(), null) + "), bhl.ScopeExtensions.T(ts, " +
        TypeExprOf(map.val_type.Get(), null) + ")).Get()";

    if(t is FuncSignature sig)
    {
      var ps = new List<string>();
      ps.Add(sig.attribs.HasFlag(FuncSignatureAttrib.Coro) ? "true" : "false");
      ps.Add("bhl.ScopeExtensions.T(ts, " + TypeExprOf(sig.return_type.Get(), null) + ")");
      for(int i = 0; i < sig.arg_types.Count; ++i)
        ps.Add("bhl.ScopeExtensions.T(ts, " + TypeExprOf(sig.arg_types[i].Get(), null) + ")");
      return "bhl.ScopeExtensions.TFunc(ts, " + string.Join(", ", ps) + ").Get()";
    }

    return RT + ".Natives.ResolveType(ts, \"" +
      (path ?? ScopeExtensions.GetFullTypePath(t).ToString()) + "\", ns)";
  }

  //NOTE: what a BHL type is in C#, for a tool generating code to sit next to the emitter's
  public static string TypeNameOf(IType t, NativeManifest manifest = null)
  {
    var e = new CsEmitter();
    e._manifest = manifest;
    return e.TypeOf(t);
  }

  void Line(string s)
  {
    _out.Append(new string(' ', _indent * 2)).Append(s).Append('\n');
  }

  //NOTE: an expression is a string, and what it is a string of matters where a value is
  //      widened into an 'any' - the Val has to be tagged with the type it really is, or a
  //      native's own type check reads it as something else. Null wherever nobody needs it
  Stack<IType> _expr_types = new Stack<IType>();
  IType _popped_type;

  void Push(string e, IType t = null)
  {
    _exprs.Push(e);
    _expr_types.Push(t);
  }

  string Pop()
  {
    _popped_type = _expr_types.Count > 0 ? _expr_types.Pop() : null;
    return _exprs.Pop();
  }

  //NOTE: a value still on the stack when a body ends is one nobody consumed, and the emitter
  //      would drop it without a word - which is how a call made for its side effect went
  //      missing for as long as it did
  void CheckDrained(string what)
  {
    if(_exprs.Count > 0)
      throw new NotSupported("'" + what + "' left a value nobody consumed: '" +
        _exprs.Peek() + "'");
  }

  //NOTE: an underflow means a sibling that should have pushed a value didn't, which is worth
  //      saying out loud rather than surfacing as 'Stack empty' from somewhere deep
  string Pop(string what)
  {
    if(_exprs.Count == 0)
      throw new NotSupported("'" + what + "' without a value to assign - " +
        "a preceding node pushed nothing");
    return Pop();
  }

  //NOTE: the foreach lowering keeps a map's enumerator in a var typed 'any', the way the VM
  //      holds it in a Val - on this side it has a type of its own
  Dictionary<Symbol, IType> _retyped = new Dictionary<Symbol, IType>();
  IType _enum_read;

  string TypeOfVar(VariableSymbol vs)
  {
    return TypeOf(_retyped.TryGetValue(vs, out var t) ? t : vs.type.Get());
  }

  //NOTE: a retyped variable is no longer the 'any' its symbol says it is
  IType AnyOfVar(VariableSymbol vs)
  {
    return _retyped.ContainsKey(vs) ? null : vs.type.Get();
  }

  //NOTE: a map's enumerator is a native class of its own, not defined in any scope - its
  //      Current is what says which map it belongs to
  static TupleType MapKV(IType t)
  {
    if(!(t is ClassSymbolNative en) || en.name != "Enumerator")
      return null;
    var kv = (en.Resolve("Current") as FuncSymbol)?.GetReturnType() as TupleType;
    return kv != null && kv.Count == 2 ? kv : null;
  }

  //NOTE: what a coro func is in C# - CoroLite's own awaitable, carrying the value if any
  string CoroTypeOf(IType t)
  {
    return t == null || t == Types.Void
      ? "CoroLite.Coro" : "CoroLite.Coro<" + TypeOf(t) + ">";
  }

  string TypeOf(IType t)
  {
    if(t == null || t == Types.Void) return "void";
    if(t == Types.Int) return "long";
    if(t == Types.Float) return "double";
    if(t == Types.Bool) return "bool";
    if(t == Types.String) return "string";
    //NOTE: a typeof() value is the type symbol, the way the VM has it
    if(t == Types.Type) return "bhl.IType";
    //NOTE: an 'any' is whatever a Val holds, kept as the Val rather than unpacked
    if(t == Types.Any) return "bhl.Val";
    if(t is ArrayTypeSymbol arr) return "List<" + TypeOf(arr.item_type.Get()) + ">";
    if(MapKV(t) is TupleType ekv)
      return "Dictionary<" + TypeOf(ekv[0].Get()) + ", " + TypeOf(ekv[1].Get()) +
        ">.Enumerator";
    //NOTE: a class declared inside another is nested in C# too, and is named through it
    if(t is ClassSymbolScript cs)
    {
      string n = cs.name;
      for(var sc = cs.scope; sc is ClassSymbol outer; sc = outer.scope)
        n = outer.name + "." + n;
      return n;
    }
    //NOTE: a native type is simply itself - the generated code names the real C# type, from
    //      the symbol when it has one and from the manifest when it doesn't. A native
    //      interface is a type the same way a native class is
    if(t is INativeType nt && (t is ClassSymbolNative || t is InterfaceSymbolNative))
    {
      if(nt.GetNativeType() != null)
        return nt.GetNativeType().FullName.Replace("+", ".");

      var te = _manifest?.Find(ScopeExtensions.GetFullTypePath((Symbol)t).ToString());
      if(te != null && te.KindOrDefault == NativeManifest.Kind.Type)
        return te.type;
    }
    if(t is InterfaceSymbolScript isy) return isy.name;
    //shortcut: enums are plain longs since the AST folds items to int literals, upgrade when
    //          a named C# enum is needed for interop
    if(t is EnumSymbolScript || t is EnumItemSymbol || t is EnumSymbolNative) return "long";
    //NOTE: BHL's multiple return values are a C# tuple
    if(t is TupleType tup)
    {
      var items = new List<string>();
      for(int i = 0; i < tup.Count; ++i)
        items.Add(TypeOf(tup[i].Get()));
      return "(" + string.Join(", ", items) + ")";
    }
    if(t is MapTypeSymbol map)
      return "Dictionary<" + TypeOf(map.key_type.Get()) + ", " + TypeOf(map.val_type.Get()) + ">";
    if(t is FuncSignature sig)
    {
      var ps = sig.arg_types.Select(a => TypeOf(a.Get())).ToList();

      //NOTE: calling a coro hands back a frame to step, not the value - the value comes off
      //      the frame once it's done
      if(sig.attribs.HasFlag(FuncSignatureAttrib.Coro))
      {
        ps.Add(RT + ".Coro");
        return "Func<" + string.Join(", ", ps) + ">";
      }

      bool is_void = sig.return_type.Get() == Types.Void;
      if(is_void)
        return ps.Count == 0 ? "Action" : "Action<" + string.Join(", ", ps) + ">";
      ps.Add(TypeOf(sig.return_type.Get()));
      return "Func<" + string.Join(", ", ps) + ">";
    }
    throw new NotSupported("type '" + t + "'");
  }

  //NOTE: inside a state machine a local is a field, and two sibling scopes may both declare
  //      'i', so the name is per symbol rather than per spelling
  //NOTE: an omitted argument was never pushed - the callee fills it, so popping one per
  //      declared parameter empties the stack. Positional until something is left out, named
  //      after that, which is the shape C# needs
  string[] CollectArgs(FuncSymbol fs, uint cargs_bits)
  {
    var info = new FuncArgsInfo(cargs_bits);
    int n = fs.GetTotalArgsNum();
    int required = fs.GetRequiredArgsNum();

    var given = new bool[n];
    for(int i = 0; i < n; ++i)
    {
      int d = i - required;
      given[i] = !(d >= 0 && info.IsDefaultArgUsed(d));
    }

    var vals = new string[n];
    for(int i = n - 1; i >= 0; --i)
      if(given[i])
        vals[i] = Pop();

    //NOTE: a default the declaration couldn't carry has to be built right here
    AST_FuncDecl decl = null;
    if(fs is FuncSymbolScript fss)
      _decls.TryGetValue(fss, out decl);

    for(int i = 0; i < n; ++i)
    {
      if(given[i] || decl == null)
        continue;

      string def, setup;
      if(!DefaultOf(decl, fs.TryGetArg(i), out def, out setup))
        continue;

      //NOTE: a constant default the signature carries is C#'s to fill; anything else is
      //      built right here, and so is everything when the signature carries none
      if(setup.Length == 0 && SigCarriesDefaults(decl, fs))
        continue;

      if(setup.Trim().Length > 0)
        _out.Append(setup);
      vals[i] = def;
      given[i] = true;
    }

    //NOTE: a native's default is in its binding, not in a declaration this can read - the
    //      manifest carries what the shim assigns, in default order
    var ne = fs is FuncSymbolNative ? EntryOf(fs) : null;
    for(int i = required; i < n && ne?.defaults != null; ++i)
    {
      int d = i - required;
      if(given[i] || d >= ne.defaults.Length || ne.defaults[d] == null)
        continue;
      vals[i] = ne.defaults[d];
      given[i] = true;
    }

    var res = new List<string>();
    bool skipped = false;
    for(int i = 0; i < n; ++i)
    {
      var a = fs.TryGetArg(i);
      if(!given[i])
      {
        skipped = true;
        continue;
      }
      string v = (a != null && a.is_ref ? "ref " : "") +
        (a != null ? AsAny(a.type.Get(), vals[i]) : vals[i]);
      if(!skipped)
      {
        res.Add(v);
        continue;
      }

      //NOTE: past a skip the position no longer says which parameter this is, so the
      //      narrowing has to happen here, where the argument's own index still does
      if(ne?.casts != null && i < ne.casts.Length && ne.casts[i] != null)
        v = "(" + ne.casts[i] + ")(" + v + ")";

      //NOTE: a C# parameter answers to the name the binding gave it, which is the BHL one
      //      only for a script func. Without it there is nothing to call the parameter, and
      //      a guess compiles into whatever happens to sit in that position
      string pname = ne != null
        ? (ne.names != null && i < ne.names.Length ? ne.names[i] : null)
        : (a != null ? Name(a) : null);
      if(pname == null)
        throw new NotSupported("a native call skipping a default argument");
      res.Add(pname + ": " + v);
    }
    return res.ToArray();
  }

  //NOTE: a default lives on the arg's AST_VarDecl as its only child, and the VM evaluates it
  //      in the callee - C# can do the same with an optional parameter, as long as the value
  //      is one it accepts there
  //NOTE: a default evaluates to an expression, and may have to emit statements to get there -
  //      a C# parameter default takes only the first kind, the rest is materialised by each
  //      call site that leaves the argument out
  //NOTE: C# wants a compile time constant, which emitting no statements doesn't make it -
  //      a call to another func emits nothing either and is still not one
  static bool IsConstExpr(IAST n)
  {
    if(n is AST_Literal)
      return true;
    if(n is AST_UnaryOpExp u && u.children.Count == 1)
      return IsConstExpr(u.children[0]);
    if(n is AST_Interim it && it.children.Count == 1)
      return IsConstExpr(it.children[0]);
    return false;
  }

  //NOTE: whether the signature could say its defaults at all - see the func decl
  bool SigCarriesDefaults(AST_FuncDecl decl, FuncSymbol fs)
  {
    for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
    {
      string d, su;
      if(DefaultOf(decl, fs.TryGetArg(i), out d, out su) && su.Length > 0)
        return false;
    }
    return true;
  }

  bool DefaultOf(AST_FuncDecl decl, Symbol arg, out string expr, out string setup)
  {
    expr = null;
    setup = null;

    if(!(decl.children[0] is AST_Tree ps))
      return false;

    foreach(var c in ps.children)
    {
      if(!(c is AST_VarDecl vd) || vd.symb != arg || vd.children.Count == 0)
        continue;

      var saved = _out;
      _out = new StringBuilder();
      int before = _exprs.Count;
      Visit(vd.children[0]);
      //NOTE: anything but a constant has to be built where it's used, even when getting
      //      there emitted nothing
      setup = _out.ToString();
      if(setup.Length == 0 && !IsConstExpr(vd.children[0]))
        setup = " ";
      _out = saved;

      if(_exprs.Count != before + 1)
        throw new NotSupported("a default argument that isn't an expression");

      expr = Pop();
      return true;
    }
    return false;
  }

  //NOTE: BHL's int is a long and its float a double, so a binding taking int or float needs
  //      narrowing right at the call
  static bool IsNamedArg(string a)
  {
    return System.Text.RegularExpressions.Regex.IsMatch(a, @"^[A-Za-z_]\w*: ");
  }

  //NOTE: 'from' is where the arguments start among the parameters - a self-first static
  //      spends its first one on the instance, so the casts are a place along
  static string[] Narrow(string[] args, NativeManifest.Entry e, int from = 0)
  {
    if(e?.casts == null)
      return args;

    var res = new string[args.Length];
    for(int i = 0; i < args.Length; ++i)
    {
      int c = i + from;
      //NOTE: 'name: value' is already narrowed, and past it the position isn't the parameter's
      if(c >= e.casts.Length || e.casts[c] == null || IsNamedArg(args[i]))
      {
        res[i] = args[i];
        continue;
      }
      res[i] = e.casts[c] == NativeManifest.TO_TYPE
        ? RT + ".AsType(" + args[i] + ")"
        : "(" + e.casts[c] + ")(" + args[i] + ")";
    }
    return res;
  }

  //NOTE: the manifest keys members by owner, "Unit.Damage", and globals by name
  NativeManifest.Entry EntryOf(Symbol s)
  {
    if(_manifest == null)
      return null;
    string owner = s.scope is ClassSymbolNative cl ? ScopeExtensions.GetFullTypePath((Symbol)cl) + "." : "";
    return _manifest.Find(owner + s.name);
  }

  string Name(Symbol s)
  {
    string n;
    if(_aliases.TryGetValue(s, out n))
      return n;
    if(_held.TryGetValue(s, out n))
      return n;
    if(_locals.TryGetValue(s, out n))
      return n;

    string pfx = "";
    for(var sm = _sm; sm != null; sm = sm.parent)
    {
      if(sm.names.TryGetValue(s, out n))
        return pfx + n;
      pfx += "__p.";
    }
    return "v_" + Ident(s.name);
  }

  //NOTE: a lowered foreach names its temporaries with a '$' in them, which C# won't take
  static string Ident(string n)
  {
    if(n.IndexOf('$') == -1)
      return n;
    return n.Replace('$', '_');
  }

  void PlanCoroSMs(IAST n, bool in_class = false)
  {
    if(n is AST_FuncDecl fd)
    {
      _decls[fd.symbol] = fd;

      //NOTE: a method is scoped to its class and a lambda has no name of its own
      if(!in_class && !(fd is AST_LambdaDecl))
      {
        string nm = Ident(fd.symbol.name);
        for(int i = 2; !_fn_taken.Add(nm); ++i)
          nm = Ident(fd.symbol.name) + "__" + i;
        _fn_names[fd.symbol] = nm;
      }

      if(fd.symbol.attribs.HasFlag(FuncAttrib.Coro) && CanBeSM(fd, fd.symbol))
        _sm_cls[fd.symbol] = "__SM" + _sm_cls.Count + "_" + Ident(fd.symbol.name);
    }

    if(n is AST_Tree t)
      foreach(var c in t.children)
        PlanCoroSMs(c, in_class || n is AST_ClassDecl);
  }

  //NOTE: a plain method may override a coro one - BHL allows it - and the override C# sees
  //      has to keep the base's shape, so the plain body lives under a name of its own
  static FuncSymbol PlainOverOfCoro(FuncSymbol fs)
  {
    if(fs.attribs.HasFlag(FuncAttrib.Coro))
      return null;

    var super = (fs.scope as ClassSymbol)?.super_class;
    var over = super?.Resolve(fs.name) as FuncSymbol;
    return over != null && over.attribs.HasFlag(FuncAttrib.Coro) ? over : null;
  }

  //NOTE: C# won't have a member named like the type it is in, which BHL allows
  string MethodName(FuncSymbol fs)
  {
    if(PlainOverOfCoro(fs) != null)
      return Ident(fs.name) + "__plain";
    return fs.name == (fs.scope as ClassSymbol)?.name ? Ident(fs.name) + "__m" : Ident(fs.name);
  }

  string FnName(FuncSymbol fs)
  {
    //NOTE: a static method is named by its class, which is where it was emitted - unless the
    //      call is from inside that very class
    string pfx = fs.IsStatic() && fs.scope is ClassSymbol own && own != _cls_sym
      ? TypeOf(own) + "." : "";

    //NOTE: a global func called from inside a class whose own member is named the same -
    //      BHL resolved it to the global one, and C# would find the member first
    if(pfx.Length == 0 && fs.scope is Namespace && _cls_sym != null &&
       _cls_sym.Resolve(fs.name) != null)
      pfx = _outer_cls + ".";

    string n;
    return pfx + (fs is FuncSymbolScript fss && _fn_names.TryGetValue(fss, out n)
      ? n : Ident(fs.name));
  }

  void FlushPending(string first = null)
  {
    if(first != null)
      _out.Append(first);
    foreach(var t in _pending)
      _out.Append(t);
    _pending.Clear();
  }

  string SMField(string type, string prefix, Symbol s, bool reset)
  {
    string n;
    if(s != null && _sm.names.TryGetValue(s, out n))
      return n;

    string name = prefix;
    for(int i = 2; _sm.taken.Contains(name); ++i)
      name = prefix + "__" + i;
    _sm.taken.Add(name);
    _sm.fields.Add("public " + type + " " + name + ";");
    if(reset)
      _sm.resets.Add(name + " = default(" + type + ");");
    if(s != null)
      _sm.names[s] = name;
    return name;
  }

  //NOTE: the return channel is a double, so a coro returning anything else needs converting
  //      back on the way out
  string FromNum(IType t, string expr)
  {
    string cs = TypeOf(t);
    if(cs == "double") return expr;
    if(cs == "bool") return "(" + expr + " != 0)";
    return "((" + cs + ")" + expr + ")";
  }

  static bool Contains(IAST n, Func<IAST, bool> pred)
  {
    if(pred(n))
      return true;
    if(n is AST_Tree t)
      foreach(var c in t.children)
        if(Contains(c, pred))
          return true;
    return false;
  }

  //NOTE: anything that can give the tick back, so the surrounding control flow has to be
  //      flattened into states instead of staying a C# if/while
  static bool IsCoroSig(IType t)
  {
    return t is FuncSignature sig && sig.attribs.HasFlag(FuncSignatureAttrib.Coro);
  }

  static bool HasSuspension(IAST n)
  {
    return Contains(n, x =>
      x is AST_Yield || x is AST_Paral || x is AST_ParalAll ||
      //NOTE: a native coro suspends the same way a script one does
      (x is AST_CallFunc c && c.symbol is FuncSymbol f && f.attribs.HasFlag(FuncAttrib.Coro)) ||
      //NOTE: a method and a func pointer suspend just as much as a plain call does
      (x is AST_CallMethod m && m.symbol is FuncSymbol mf && mf.attribs.HasFlag(FuncAttrib.Coro)) ||
      (x is AST_CallFuncPtrVar pv && pv.symbol is VariableSymbol vs && IsCoroSig(vs.type.Get())) ||
      (x is AST_CallFuncPtr p && IsCoroSig((p.symbol as ITyped)?.GetIType())));
  }

  //NOTE: only a ref arg is left out - a field can't hold a ref, and C# won't take one on an
  //      iterator either, so such a coro func has no lowering here at all
  static bool CanBeSM(AST_FuncDecl ast, FuncSymbolScript fs)
  {
    for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
      if(fs.TryGetArg(i).is_ref)
        return false;
    return true;
  }

  //NOTE: the frame holding 'this', which from inside a paral branch is a few __p's away
  string ThisRef()
  {
    string pfx = "";
    for(var sm = _sm; sm != null; sm = sm.parent)
    {
      if(sm.has_this)
        return pfx + "__this";
      pfx += "__p.";
    }
    return "this";
  }

  //NOTE: what Coro.__val, a double, can hold on its own
  static bool CarriedByVal(IType t)
  {
    //NOTE: a bool isn't a double, so it rides in the typed field like everything else
    return t == Types.Int || t == Types.Float ||
           t is EnumSymbolScript || t is EnumSymbolNative;
  }

  //NOTE: through a base reference the frame class has no name, but Coro<T> does
  string CoroResult(IType ret, string co, bool concrete)
  {
    string t = TypedReturn(ret);
    if(t == null)
      return FromNum(ret, co + ".__val");
    return concrete ? co + ".__valt" : "((" + RT + ".Coro<" + t + ">)" + co + ").__valt";
  }

  string TypedReturn(IType t)
  {
    return t == null || t == Types.Void || CarriedByVal(t) ? null : TypeOf(t);
  }

  //NOTE: the way from the current frame to the one a return lands in - the func's own, or
  //      the lambda's when there is one in between
  string Root()
  {
    string pfx = "";
    for(var sm = _sm; sm.parent != null && !sm.own_return; sm = sm.parent)
      pfx += "__p.";
    return pfx;
  }

  //NOTE: true when a return here has to tell the frames above to unwind
  bool ReturnsThroughParal()
  {
    return _sm.parent != null && !_sm.own_return;
  }

  //NOTE: a suspension point - the state to resume at, and the label to resume into
  string SMSuspend()
  {
    int st = ++_sm.states;
    _sm.resume.Add("case " + st + ": goto __L" + st + ";");
    return st.ToString();
  }

  //////////////////////////////// structure

  public override void DoVisit(AST_Module ast) { VisitChildren(ast); }
  public override void DoVisit(AST_Interim ast) { VisitChildren(ast); }
  public override void DoVisit(AST_Seq ast) { EmitBlock(ast); }
  public override void DoVisit(AST_FuncBody ast) { EmitBlock(ast); }

  //NOTE: 'defer' runs when the scope leaves, by any path, which is try/finally - so the rest
  //      of the block has to be emitted inside the try, and the emitter only learns a defer
  //      is there when it reaches it
  //NOTE: emits into a buffer of its own and hands it back, so the caller can decide where
  //      it goes - or whether there was anything at all
  string Capture(Action a)
  {
    var saved = _out;
    _out = new StringBuilder();
    try { a(); return _out.ToString(); }
    finally { _out = saved; }
  }

  void EmitBlock(AST_Tree ast)
  {
    EmitBlockFrom(ast, 0);
  }

  //NOTE: from an index, because what follows a defer is a scope of its own - a second defer
  //      in the same block nests inside the first, which is also what makes them unwind in
  //      reverse
  void EmitBlockFrom(AST_Tree ast, int from)
  {
    for(int i = from; i < ast.children.Count; ++i)
    {
      if(!(ast.children[i] is AST_Defer def))
      {
        Visit(ast.children[i]);
        continue;
      }

      if(_sm != null)
      {
        //NOTE: a state machine suspends by returning, which a finally would mistake for an
        //      exit - so the armed defers are tracked by hand and run on every real exit
        int d = _sm.defers.Count;
        _sm.defers.Add(null);
        Line("__defers |= " + (1 << d) + ";");
        EmitBlockFrom(ast, i + 1);
        Line("__Defers(" + d + ");");

        var saved_out = _out;
        int saved_indent = _indent;
        bool was_in_defer = _in_defer;
        _out = new StringBuilder();
        _indent = _cls_indent + 5;
        _in_defer = true;
        VisitChildren(def);
        _in_defer = was_in_defer;
        _sm.defers[d] = _out.ToString();
        _out = saved_out;
        _indent = saved_indent;
        return;
      }

      //NOTE: a finally never runs for a coro that was cancelled - the state machine is
      //      simply dropped - so a defer belongs to the coro, which is what Coro.Defer is
      //shortcut: it runs when the coro ends rather than when this block does, which differs
      //          only for a defer nested inside one; upgrade when a script needs that
      if(Async && _in_coro)
      {
        Line("CoroLite.Coro.Defer(() =>");
        Line("{");
        ++_indent;
        bool was_in_defer_a = _in_defer;
        _in_defer = true;
        VisitChildren(def);
        _in_defer = was_in_defer_a;
        --_indent;
        Line("});");
        EmitBlockFrom(ast, i + 1);
        return;
      }

      Line("try");
      Line("{");
      ++_indent;
      EmitBlockFrom(ast, i + 1);
      --_indent;
      Line("}");
      Line("finally");
      Line("{");
      ++_indent;
      VisitChildren(def);
      --_indent;
      Line("}");
      return;
    }
  }
  //NOTE: nothing to emit - all modules share one class, see Emit()
  public override void DoVisit(AST_Import ast) {}

  public override void DoVisit(AST_FuncDecl ast)
  {
    var fs = ast.symbol;
    bool was_coro = _in_coro;
    var was_ret = _ret_type;
    bool was_forced = _force_frames;
    //NOTE: decided per func, so one construct the async style cannot say doesn't cost the
    //      shape of every other func in the module
    _force_frames = _style == Style.Async && _frames_funcs.Contains(fs);
    _in_coro = fs.attribs.HasFlag(FuncAttrib.Coro);
    _ret_type = fs.GetReturnType();

    //NOTE: a default C# can't express makes every parameter after it required again, and
    //      an optional one may not come before a required one - so once one of them can't
    //      be said in the signature, none of them are, and the call site fills them all
    bool sig_defaults = true;
    for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
    {
      string d, su;
      if(DefaultOf(ast, fs.TryGetArg(i), out d, out su) && su.Length > 0)
        sig_defaults = false;
    }

    var args = new List<string>();
    for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
    {
      var a = fs.TryGetArg(i);
      string def, setup;
      bool has = DefaultOf(ast, a, out def, out setup) && sig_defaults;
      //NOTE: a variadic arg is the last one and is always passed, but C# won't have a
      //      required parameter after an optional one - so it takes a default it never uses
      bool variadic = fs.signature.attribs.HasFlag(FuncSignatureAttrib.VariadicArgs) &&
        i == fs.GetTotalArgsNum() - 1;
      args.Add((a.is_ref ? "ref " : "") + TypeOf(a.type.Get()) + " " + Name(a) +
        (has && setup.Length == 0 ? " = " + def : variadic ? " = null" : ""));
    }

    string mods = "public static ";
    if(_in_method)
    {
      //NOTE: the plain body of a method overriding a coro one overrides nothing itself -
      //      the adapter that keeps the base's shape is the override
      if(PlainOverOfCoro(fs) != null)
        mods = "public ";
      else if(fs.attribs.HasFlag(FuncAttrib.Virtual))
        mods = "public virtual ";
      else if(fs.attribs.HasFlag(FuncAttrib.Override))
        mods = "public override ";
      else if(fs.IsStatic())
        mods = "public static ";
      else
        mods = "public ";
    }
    //NOTE: an async coro func is a C# method like any other - the value comes back as the
    //      Coro's own result, so there is no __ret and no frame class
    if(_in_coro && Async)
    {
      Line(mods + "async " + CoroTypeOf(fs.GetReturnType()) + " " +
           (_in_method ? MethodName(fs) : FnName(fs)) +
           "(" + string.Join(", ", args) + ")");
      Line("{");
      ++_indent;
      _locals.Clear();
      _local_names.Clear();
      for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
        DeclareLocal(fs.TryGetArg(i));
      OpenHolder(ast.children[1]);
      bool was_body_a = _in_body;
      _in_body = true;
      Visit(ast.children[1]);
      _in_body = was_body_a;
      CheckDrained(fs.name);
      CloseHolder();
      --_indent;
      Line("}");
      FlushPending();
      _in_coro = was_coro;
      _ret_type = was_ret;
      _force_frames = was_forced;
      return;
    }

    if(_in_coro)
    {
      //NOTE: the value leaves through __ret, a frame can't return one. It takes a default
      //      because C# won't have a required parameter after an optional one
      args.Add(RT + ".Ret __ret = null");

      string sm_cls;
      if(!_sm_cls.TryGetValue(fs, out sm_cls))
        throw new NotSupported("a coro func with a ref arg");

      EmitCoroSM(ast, fs, args, sm_cls, mods);
      _in_coro = was_coro;
      _force_frames = was_forced;
      EmitCoroValSeam(fs);
      return;
    }

    Line(mods + TypeOf(fs.GetReturnType()) + " " + (_in_method ? MethodName(fs) : FnName(fs)) +
         "(" + string.Join(", ", args) + ")");

    Line("{");
    ++_indent;
    //NOTE: a parameter is already declared by the signature
    _locals.Clear();
    _local_names.Clear();
    for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
      DeclareLocal(fs.TryGetArg(i));
    OpenHolder(ast.children[1]);
    //NOTE: child 0 is the params interim, child 1 the body
    bool was_body = _in_body;
    _in_body = true;
    Visit(ast.children[1]);
    _in_body = was_body;
    CheckDrained(fs.name);
    CloseHolder();
    --_indent;
    Line("}");

    EmitValSeam(fs);

    //NOTE: a coro lambda made in here is a class of its own, written out next to the func
    FlushPending();

    _in_coro = was_coro;
    _ret_type = was_ret;
    _force_frames = was_forced;
  }

  //NOTE: the same shape the C# compiler builds for an iterator, except it's ours so it can be
  //      pooled - locals become fields, every suspension point becomes a state, and the
  //      control flow around one is flattened into gotos. Dispose() returns it to the pool.
  void EmitCoroSM(AST_FuncDecl ast, FuncSymbolScript fs, List<string> arg_decls, string cls,
    string mods)
  {
    var sm = new CoroSM();
    sm.cls = cls;
    sm.has_this = _in_method;
    sm.ret_typed = TypedReturn(fs.GetReturnType());
    sm.ret_type = fs.GetReturnType();
    var prev_sm = _sm;
    _sm = sm;

    var init = new List<string>();
    for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
    {
      var a = fs.TryGetArg(i);
      string f = SMField(TypeOf(a.type.Get()), "v_" + Ident(a.name), a, false);
      init.Add("__sm." + f + " = v_" + Ident(a.name) + ";");
    }
    sm.taken.Add("__ret");
    init.Add("__sm.__ret = __ret;");
    if(sm.has_this)
    {
      sm.taken.Add("__this");
      sm.fields.Add("public " + _cls_name + " __this;");
      init.Add("__sm.__this = this;");
    }
    _sm = prev_sm;

    //NOTE: a virtual coro method can't return its own frame class, an override's would be a
    //      different type - so every coro method hands back the base
    sm.has_parent_ref = false;
    EmitSMClass(sm, ast.children[1], arg_decls, init,
      sm.has_this ? Ident(fs.name) : FnName(fs), prev_sm,
      sm.has_this ? mods : "public static ",
      sm.has_this ? RT + ".Coro" : cls, top: true);
  }

  //NOTE: one generated frame class - the body first, because only emitting it reveals which
  //      locals, child coros and defers it needs
  void EmitSMClass(CoroSM sm, IAST body_ast, List<string> arg_decls, List<string> init,
    string factory, CoroSM parent, string factory_mods, string factory_ret, bool top)
  {
    var prev_sm = _sm;
    _sm = sm;
    sm.parent = parent;
    sm.has_defers = Contains(body_ast, n => n is AST_Defer);
    sm.needs_req = (!sm.has_parent_ref || sm.own_return) &&
      Contains(body_ast, n => n is AST_Paral || n is AST_ParalAll);

    //NOTE: a branch body is emitted inline inside its parent's, but its breaks and continues
    //      belong to its own loops
    var saved_breaks = _break_labels;
    var saved_conts = _cont_labels;
    var saved_floors = _defer_floors;
    var saved_exprs = _exprs;
    var saved_expr_types = _expr_types;
    //NOTE: a frame reaches the holder through its own __h field, not through the enclosing
    //      func's local, so neither that map nor the enclosing declarations carry inside
    bool saved_plain = _in_plain_lambda;
    _in_plain_lambda = false;
    var saved_aliases = _aliases;
    var saved_held = _held;
    var saved_locals = _locals;
    var saved_local_names = _local_names;
    _aliases = new Dictionary<Symbol, string>();
    _held = new Dictionary<Symbol, string>();
    _locals = new Dictionary<Symbol, string>();
    _local_names = new HashSet<string>();
    _break_labels = new Stack<string>();
    _cont_labels = new Stack<string>();
    _defer_floors = new Stack<int>();
    _exprs = new Stack<string>();
    _expr_types = new Stack<IType>();


    //NOTE: the body is emitted first because only then is the field list known
    var saved_out = _out;
    int saved_indent = _indent;
    if(top)
      _cls_indent = saved_indent;
    _out = new StringBuilder();
    _indent = _cls_indent + 2;
    bool was_body2 = _in_body;
    _in_body = true;
    Visit(body_ast);
    _in_body = was_body2;
    string body = _out.ToString();

    //NOTE: the class goes next to the func, not wherever emission happens to be
    _out = new StringBuilder();
    _indent = _cls_indent;

    //NOTE: sealed so the JIT can devirtualize MoveNext at a call site that knows the class
    Line("public sealed class " + sm.cls + " : " + RT + ".Coro" +
      (sm.ret_typed != null ? "<" + sm.ret_typed + ">" : ""));
    Line("{");
    ++_indent;
    foreach(var f in sm.fields)
      Line(f);
    if(sm.has_parent_ref)
      Line("public " + parent.cls + " __p;");
    if(sm.holder_cls != null)
      Line("public " + sm.holder_cls + " __h;");
    //NOTE: a branch never gets one, but it shares the exit path that writes through it
    Line("public " + RT + ".Ret __ret;");
    Line("public int __state;");
    Line("public bool __pooled;");
    if(sm.needs_req)
    {
      Line("public bool __req;");
      //NOTE: a break in a paral branch means the loop around the paral, which is a frame away
      Line("public bool __brk;");
    }
    if(sm.has_defers)
      Line("public int __defers;");
    //NOTE: an intrusive free list, so renting is two field reads and no allocation
    //NOTE: [ThreadStatic] like the VM's own pools. Keeping the head here rather than as a
    //      static of the generated class costs ~20%, an unguarded static would win it back
    string pool = RT + ".CoroPool<" + sm.cls + ">.head";
    Line("public " + sm.cls + " __next;");
    Line("public static " + sm.cls + " __Get()");
    Line("{");
    ++_indent;
    Line("var c = " + pool + ";");
    Line("if(c == null) return new " + sm.cls + "();");
    Line(pool + " = c.__next;");
    Line("c.__next = null;");
    Line("return c;");
    --_indent;
    Line("}");

    Line("public override bool MoveNext()");
    Line("{");
    ++_indent;
    Line("switch(__state)");
    Line("{");
    ++_indent;
    Line("case -1: return false;");
    foreach(var r in sm.resume)
      Line(r);
    --_indent;
    Line("}");
    _out.Append(body);
    //NOTE: the single exit - a caller that passed a Ret still gets its value there
    Line("__done: ;");
    if(sm.has_defers)
      Line("__Defers(0);");
    Line("if(__ret != null) __ret.val = __val;");
    Line("__state = -1;");
    Line("return false;");
    --_indent;
    Line("}");

    if(sm.has_defers)
    {
      //NOTE: descending, so an inner defer runs before the one that encloses it
      Line("void __Defers(int from)");
      Line("{");
      ++_indent;
      Line("for(int d = " + (sm.defers.Count - 1) + "; d >= from; --d)");
      Line("{");
      ++_indent;
      Line("if((__defers & (1 << d)) == 0) continue;");
      Line("__defers &= ~(1 << d);");
      Line("switch(d)");
      Line("{");
      ++_indent;
      for(int d = 0; d < sm.defers.Count; ++d)
      {
        Line("case " + d + ":");
        Line("{");
        _out.Append(sm.defers[d]);
        Line("}");
        Line("break;");
      }
      --_indent;
      Line("}");
      --_indent;
      Line("}");
      --_indent;
      Line("}");
    }

    Line("public override void Dispose()");
    Line("{");
    ++_indent;
    //NOTE: the drive loop disposes on the way out too, and a cancelled parent disposes again
    Line("if(__pooled) return;");
    Line("__pooled = true;");
    //NOTE: the callee unwinds before the caller does, like nested finallys
    foreach(var c in sm.children)
      Line("if(" + c + " != null) { " + c + ".Dispose(); " + c + " = null; }");
    if(sm.has_defers)
      Line("__Defers(0);");
    Line("__next = " + pool + "; " + pool + " = this;");
    --_indent;
    Line("}");

    --_indent;
    Line("}");

    //NOTE: returns the class, not IEnumerator<Tick> - a caller that knows the concrete type
    //      calls MoveNext directly instead of through the interface
    Line(factory_mods + factory_ret + " " + factory +
         "(" + string.Join(", ", arg_decls) + ")");
    Line("{");
    ++_indent;
    Line("var __sm = " + sm.cls + ".__Get();");
    Line("__sm.__state = 0;");
    Line("__sm.__pooled = false;");
    //NOTE: only a func that may reach the exit without a value needs it cleared - one that
    //      returns something assigns it on every path, which BHL insists on
    if(sm.ret_typed == null && (sm.ret_type == null || sm.ret_type == Types.Void))
      Line("__sm.__val = 0;");
    if(sm.needs_req)
    {
      Line("__sm.__req = false;");
      Line("__sm.__brk = false;");
    }
    if(sm.has_defers)
      Line("__sm.__defers = 0;");
    foreach(var r in sm.resets)
      Line("__sm." + r);
    foreach(var i in init)
      Line(i);
    Line("return __sm;");
    --_indent;
    Line("}");

    string text = _out.ToString();
    _out = saved_out;
    _indent = saved_indent;

    if(top)
      FlushPending(text);
    else
      _pending.Add(text);

    CheckDrained(sm.cls);

    _in_plain_lambda = saved_plain;
    _local_names = saved_local_names;
    _locals = saved_locals;
    _held = saved_held;
    _aliases = saved_aliases;
    _exprs = saved_exprs;
    _expr_types = saved_expr_types;
    _defer_floors = saved_floors;
    _cont_labels = saved_conts;
    _break_labels = saved_breaks;
    _sm = prev_sm;
  }

  public override void DoVisit(AST_If ast)
  {
    if(_sm != null && HasSuspension(ast))
    {
      string end = "__if" + (_tmp++) + "e";
      for(int b = 0; b < ast.BranchCount(); ++b)
      {
        string next = "__if" + (_tmp++) + "n";
        Visit(ast.BranchCond(b));
        Line("if(!(" + Pop() + ")) goto " + next + ";");
        Visit(ast.BranchBody(b));
        Line("goto " + end + ";");
        Line(next + ": ;");
      }
      var els_flat = ast.ElseBody();
      if(els_flat != null)
        Visit(els_flat);
      Line(end + ": ;");
      return;
    }

    //NOTE: a ternary is an if whose branches are expressions, not blocks - it has to come
    //      out as one, because whoever asked for it is waiting for a value
    if(ast.BranchCount() == 1 && ast.children.Count == 3 &&
       ast.BranchBody(0) is AST_Interim && ast.children[2] is AST_Interim)
    {
      string cond_x = Capture(() => Visit(ast.BranchCond(0)));
      string yes_x = Capture(() => Visit(ast.BranchBody(0)));
      string no_x = Capture(() => Visit(ast.children[2]));

      if(cond_x.Length == 0 && yes_x.Length == 0 && no_x.Length == 0 &&
         _exprs.Count >= 3)
      {
        var no = Pop();
        var yes = Pop();
        var cond_v = Pop();
        Push("(" + cond_v + " ? " + yes + " : " + no + ")");
        return;
      }
      throw new NotSupported("a ternary whose branches need statements");
    }

    //NOTE: a condition may need statements to get to its value, and those can't sit between
    //      a closing brace and an 'else if' - such a branch nests inside an else block
    int opened = 0;
    for(int b = 0; b < ast.BranchCount(); ++b)
    {
      var saved = _out;
      _out = new StringBuilder();
      Visit(ast.BranchCond(b));
      string setup = _out.ToString();
      _out = saved;
      string cond = Pop();

      if(b > 0 && setup.Length > 0)
      {
        Line("else");
        Line("{");
        ++_indent;
        ++opened;
      }

      _out.Append(setup);
      Line((b == 0 || setup.Length > 0 ? "if(" : "else if(") + cond + ")");
      Line("{");
      ++_indent;
      Visit(ast.BranchBody(b));
      --_indent;
      Line("}");
    }

    var els = ast.ElseBody();
    if(els != null)
    {
      Line("else");
      Line("{");
      ++_indent;
      Visit(els);
      --_indent;
      Line("}");
    }

    while(opened-- > 0)
    {
      --_indent;
      Line("}");
    }
  }

  static bool HasContinueMarker(IAST body)
  {
    //NOTE: a for's marker sits among the body's own statements, nested loops carry their own
    if(!(body is AST_Tree t))
      return false;
    foreach(var c in t.children)
      if(c is AST_Continue k && k.jump_marker)
        return true;
    return false;
  }

  //NOTE: true when it came out as a for - the condition has to be an expression and the
  //      increment one statement, which is what the lowering of a for actually leaves
  bool EmitForLoop(AST_While ast, string label)
  {
    string cond_stmts = Capture(() => Visit(ast.children[0]));
    if(cond_stmts.Length > 0 || _exprs.Count == 0)
      return false;
    string cond = Pop();

    var body = ast.children[1] as AST_Tree;
    if(body == null)
      return false;

    int mark = -1;
    for(int i = 0; i < body.children.Count; ++i)
    {
      if(body.children[i] is AST_Continue k && k.jump_marker)
      {
        mark = i;
        break;
      }
    }
    if(mark < 0)
      return false;

    //NOTE: everything past the marker is the increment, and a for takes it as an expression
    var incr = new StringBuilder();
    for(int i = mark + 1; i < body.children.Count; ++i)
      incr.Append(Capture(() => Visit(body.children[i])));

    string inc = incr.ToString().Trim();
    if(inc.Length == 0 || inc.Contains("\n") || !inc.EndsWith(";"))
      return false;
    inc = inc.Substring(0, inc.Length - 1);

    Line("for(; " + cond + "; " + inc + ")");
    Line("{");
    ++_indent;

    //NOTE: null says a plain 'continue' reaches the increment, no label in sight
    _cont_labels.Push(null);
    _break_labels.Push(null);
    _defer_floors.Push(_sm == null ? 0 : _sm.defers.Count);
    for(int i = 0; i < mark; ++i)
      Visit(body.children[i]);
    _defer_floors.Pop();
    _break_labels.Pop();
    _cont_labels.Pop();

    --_indent;
    Line("}");
    return true;
  }

  public override void DoVisit(AST_While ast)
  {
    string label = "__cont" + (_tmp++);
    bool marked = HasContinueMarker(ast.children[1]);

    if(_sm != null && HasSuspension(ast))
    {
      string top = "__w" + (_tmp++) + "t";
      string end = "__w" + (_tmp++) + "e";

      Line(top + ": ;");
      Visit(ast.children[0]);
      Line("if(!(" + Pop() + ")) goto " + end + ";");

      _cont_labels.Push(label);
      _break_labels.Push(end);
      _defer_floors.Push(_sm.defers.Count);
      Visit(ast.children[1]);
      if(!marked)
        Line(label + ": ;");
      _defer_floors.Pop();
      _break_labels.Pop();
      _cont_labels.Pop();

      Line("goto " + top + ";");
      Line(end + ": ;");
      return;
    }

    //NOTE: BHL's for is a while whose increment sits after a continue marker, so a continue
    //      has to reach it - which is what a C# for's own incrementor does, and then the
    //      label and its goto are not needed at all
    if(Async && marked && EmitForLoop(ast, label))
      return;

    //NOTE: the condition is re-evaluated each pass, so it's emitted inside the loop
    Line("while(true)");
    Line("{");
    ++_indent;
    Visit(ast.children[0]);
    Line("if(!(" + Pop() + ")) break;");

    _cont_labels.Push(label);
    _break_labels.Push(null);
    _defer_floors.Push(_sm == null ? 0 : _sm.defers.Count);
    Visit(ast.children[1]);
    //NOTE: a plain while has no marker, so its continue lands at the end of the body
    if(!marked)
      Line(label + ": ;");
    _defer_floors.Pop();
    _break_labels.Pop();
    _cont_labels.Pop();

    --_indent;
    Line("}");
  }

  public override void DoVisit(AST_DoWhile ast)
  {
    if(_sm != null && HasSuspension(ast))
    {
      string top = "__d" + (_tmp++) + "t";
      string end = "__d" + (_tmp++) + "e";
      string cont = "__cont" + (_tmp++);

      //NOTE: a do-while always ends in a marker, which lands the label itself
      bool marked = HasContinueMarker(ast.children[0]);

      Line(top + ": ;");
      _cont_labels.Push(cont);
      _break_labels.Push(end);
      _defer_floors.Push(_sm.defers.Count);
      Visit(ast.children[0]);
      _defer_floors.Pop();
      _break_labels.Pop();
      _cont_labels.Pop();
      if(!marked)
        Line(cont + ": ;");
      Visit(ast.children[1]);
      Line("if(" + Pop() + ") goto " + top + ";");
      Line(end + ": ;");
      return;
    }

    //NOTE: a continue lands at the end of the body and falls into the condition, which is
    //      what C#'s own does in a do-while
    string cont_lbl = "__cont" + (_tmp++);
    bool dw_marked = HasContinueMarker(ast.children[0]);

    Line("do");
    Line("{");
    ++_indent;
    _cont_labels.Push(cont_lbl);
    _break_labels.Push(null);
    _defer_floors.Push(_sm == null ? 0 : _sm.defers.Count);
    Visit(ast.children[0]);
    _defer_floors.Pop();
    _break_labels.Pop();
    _cont_labels.Pop();
    if(!dw_marked)
      Line(cont_lbl + ": ;");
    --_indent;
    Line("}");
    Visit(ast.children[1]);
    Line("while(" + Pop() + ");");
  }

  void UnwindLoopDefers()
  {
    if(_sm != null && _sm.has_defers && _defer_floors.Count > 0)
      Line("__Defers(" + _defer_floors.Peek() + ");");
  }

  public override void DoVisit(AST_Break ast)
  {
    //NOTE: nothing to break out of inside a branch means the loop is around the paral -
    //      a lambda cannot leave the method, so the flag says so and the branch ends
    var esc_b = Escaping();
    if(esc_b != null)
    {
      UnwindLoopDefers();
      Line(esc_b.brk + " = true;");
      Line("return;");
      return;
    }

    //NOTE: nothing to break out of in here means the loop is around the paral this branch
    //      belongs to - raise the flag its driver checks and end the branch
    if(_break_labels.Count == 0 && _sm != null && _sm.parent != null && !_sm.own_return)
    {
      UnwindLoopDefers();
      Line(Root() + "__brk = true;");
      Line("goto __done;");
      return;
    }

    UnwindLoopDefers();
    //NOTE: a flattened loop is no longer a C# loop, so break has to be a goto
    if(_break_labels.Count > 0 && _break_labels.Peek() != null)
      Line("goto " + _break_labels.Peek() + ";");
    else
      Line("break;");
  }
  public override void DoVisit(AST_Continue ast)
  {
    if(_cont_labels.Count == 0)
      throw new NotSupported("a continue whose loop is outside this frame");

    if(ast.jump_marker)
    {
      if(_cont_labels.Peek() != null)
        Line(_cont_labels.Peek() + ": ;");
      return;
    }
    UnwindLoopDefers();
    if(_cont_labels.Peek() == null)
      Line("continue;");
    else
      Line("goto " + _cont_labels.Peek() + ";");
  }

  public override void DoVisit(AST_Return ast)
  {
    VisitChildren(ast);

    //NOTE: a return written in a branch is the enclosing func's, which a lambda cannot do
    var esc_r = Escaping();
    if(esc_r != null)
    {
      if(_ret_type != null && _ret_type != Types.Void)
      {
        if(_ret_type is TupleType rtup_e)
        {
          var vs = new List<string>();
          for(int i = 0; i < rtup_e.Count; ++i)
            vs.Add(Pop());
          Line(esc_r.val + " = (" + string.Join(", ", vs) + ");");
        }
        else
          Line(esc_r.val + " = " + Pop() + ";");
      }
      Line(esc_r.req + " = true;");
      Line("return;");
      return;
    }

    //NOTE: the values were pushed in reverse, so popping gives them back in order
    if(_ret_type is TupleType rt)
    {
      var vals = new List<string>();
      for(int i = 0; i < rt.Count; ++i)
        vals.Add(Pop());

      if(_sm == null)
      {
        Line("return (" + string.Join(", ", vals) + ");");
        return;
      }

      string root = Root();
      Line(root + "__valt = (" + string.Join(", ", vals) + ");");
      if(ReturnsThroughParal())
        Line(root + "__req = true;");
      Line("goto __done;");
      return;
    }

    if(_sm != null && !_in_plain_lambda)
    {
      if(_in_defer)
        throw new NotSupported("a return inside a defer of a coro func");

      //NOTE: a branch's return is the func's - it parks the value on the func's frame and
      //      raises the flag every paral driver on the way out checks. A lambda returns from
      //      itself, so its value stays on its own frame
      string root = Root();
      if(_exprs.Count == 0 && _ret_type != null && _ret_type != Types.Void)
        throw new NotSupported("a return without the value its func declares");
      if(_exprs.Count > 0)
        Line(root + (TypedReturn(_ret_type) != null ? "__valt = " : "__val = ") +
          AsAny(_ret_type, Pop()) + ";");
      if(ReturnsThroughParal())
        Line(root + "__req = true;");
      Line("goto __done;");
    }
    else
    {
      if(_exprs.Count == 0 && _ret_type != null && _ret_type != Types.Void)
        throw new NotSupported("a return without the value its func declares");
      Line(_exprs.Count > 0 ? "return " + AsAny(_ret_type, Pop()) + ";" : "return;");
    }
  }

  public override void DoVisit(AST_Yield ast)
  {
    if(Async)
    {
      Line("await CoroLite.Coro.Yield();");
      return;
    }

    if(_sm == null)
      throw new NotSupported("yield outside a coro func");

    string st = SMSuspend();
    Line("__state = " + st + "; return true;");
    Line("__L" + st + ": ;");
  }

  //////////////////////////////// variables

  public override void DoVisit(AST_VarDecl ast)
  {
    var vs = ast.symb;
    //NOTE: a class's own field is declared with the class, whether static or not
    if(vs.scope is ClassSymbol)
      return;

    string t = TypeOf(vs.type.Get());
    if(_held.ContainsKey(vs))
    {
      Line(Name(vs) + " = default(" + t + ");");
      return;
    }
    if(_sm != null && !(vs is GlobalVariableSymbol))
    {
      Line(SMField(t, "v_" + Ident(vs.name), vs, true) + " = default(" + t + ");");
      return;
    }
    Line(Mods(vs) + t + " " + (vs is GlobalVariableSymbol ? Name(vs) : DeclareLocal(vs)) +
      " = default(" + t + ");");
  }

  //NOTE: a static field belongs to the class, not to an instance - nothing was pushed for
  //      it and nothing is popped
  string StaticFieldOf(FieldSymbol f)
  {
    return f.IsStatic() && f.scope is ClassSymbol cs ? TypeOf(cs) + "." + MemberName(f) : null;
  }

  public override void DoVisit(AST_VarRead ast)
  {
    if(ast.symbol is FieldSymbol fld)
    {
      string sf = StaticFieldOf(fld);
      if(sf != null)
      {
        Push(sf);
        return;
      }

      //NOTE: the instance was pushed by a preceding sibling
      var fe = EntryOf(fld);
      if(fld.scope is MapTypeSymbol && fld.name == "$Enumerator")
        _enum_read = fld.type.Get();
      Push(AsBhl(fld.type.Get(), Pop() + "." + MemberName(fld), fe?.ret != null),
        fld.type.Get());
      return;
    }
    Push(ast.symbol.name == "this" ? ThisRef() : Name(ast.symbol),
      ast.symbol is VariableSymbol rvs
        ? (_retyped.TryGetValue(rvs, out var rt2) ? rt2 : rvs.type.Get()) : null);
  }

  //NOTE: a module level var becomes a field of the static class, a local stays a local
  static string Mods(VariableSymbol vs) { return vs is GlobalVariableSymbol ? "public static " : ""; }

  //NOTE: a native member keeps its own name, only a script one is prefixed - an array's Count
  //      is a native field and C#'s List spells it the same
  string MemberName(FieldSymbol f)
  {
    //NOTE: a builtin is a native class too, but it is BHL's own and the manifest never
    //      mentions it - these are all the ones whose name isn't already the C# one
    if(f.scope == Types.Type && f.name == "Name")
      return "GetName()";
    //NOTE: a foreach over a map is lowered onto these two, which C# spells as calls
    if(f.scope is MapTypeSymbol && f.name == "$Enumerator")
      return "GetEnumerator()";
    if(f.name == "Next" && MapKV(f.scope as IType) != null)
      return "MoveNext()";
    if(f.scope is StringSymbol && f.name == "Count")
      return "Length";

    if(f.scope is ClassSymbolNative)
      return EntryOf(f)?.member ?? f.name;
    //NOTE: a map's Count is C#'s too, like an array's
    return f.scope is ArrayTypeSymbol || f.scope is MapTypeSymbol
      ? f.name : "v_" + Ident(f.name);
  }

  //NOTE: and back: what the C# member hands over isn't what BHL calls it either
  string AsBhl(IType bhl_type, string expr, bool needed)
  {
    return needed ? "((" + TypeOf(bhl_type) + ")" + expr + ")" : expr;
  }

  //NOTE: an 'any' is a Val, and C# would reach for its implicit operators to make one - a
  //      long goes through the double one and comes out a float, which 'is int' then denies.
  //      ToVal has an overload per BHL type and an identity one for a Val already
  static bool IsAnyContainer(IType t)
  {
    if(t is ArrayTypeSymbol a)
      return a.item_type.Get() == Types.Any;
    if(t is MapTypeSymbol m)
      return m.val_type.Get() == Types.Any;
    return false;
  }

  string AsAny(IType target, string expr)
  {
    //NOTE: BHL takes a plain func where a coro one is wanted - the caller still steps a
    //      Coro, so it gets one that is finished already and carrying the value
    if(target is FuncSignature want && want.attribs.HasFlag(FuncSignatureAttrib.Coro) &&
       _popped_type is FuncSignature have &&
       !have.attribs.HasFlag(FuncSignatureAttrib.Coro))
    {
      var ps = new List<string>();
      for(int i = 0; i < want.arg_types.Count; ++i)
        ps.Add("__c" + i);

      string call = expr + "(" + string.Join(", ", ps) + ")";
      var rt = have.return_type.Get();
      string body = rt == Types.Void ? "{ " + call + "; return " + RT + ".Done(); }"
        : TypedReturn(rt) != null ? RT + ".DoneT(" + call + ")" : RT + ".Done(" + call + ")";

      return "((" + TypeOf(target) + ")((" + string.Join(", ", ps) + ") => " + body + "))";
    }

    //NOTE: BHL widens a typed array or map to an 'any' one without copying - the same list,
    //      with each item written through it checked. Typed C# containers can't be two types
    //      at once, and generics will retire the feature, so it is refused outright rather
    //      than viewed through an adapter nobody will want
    if(IsAnyContainer(target) && _popped_type != null && !IsAnyContainer(_popped_type) &&
       (_popped_type is ArrayTypeSymbol || _popped_type is MapTypeSymbol))
      throw new NotSupported("widening a typed container to an 'any' one");

    if(target != Types.Any)
      return expr;

    //NOTE: a nil needs no conversion - C# takes 'default' as whatever it is assigned to,
    //      and asking ToVal would not know which overload was meant
    if(expr == "default")
      return expr;

    //NOTE: an object's Val needs the BHL type to tag it with, which only the value's own
    //      type can say - a guess would make 'is' and a native's type check read it wrong
    if(_popped_type != null && _popped_type != Types.Any && PushOf(_popped_type) == null)
      return RT + ".ToVal(" + expr + ", " + TypeRef(_popped_type) + ")";

    return RT + ".ToVal(" + expr + ")";
  }

  //NOTE: a native field's C# type may be narrower than the BHL one it was bound as
  string FieldVal(FieldSymbol f, string val)
  {
    var e = EntryOf(f);
    return e?.casts != null && e.casts.Length > 0 && e.casts[0] != null
      ? "(" + e.casts[0] + ")(" + val + ")" : val;
  }

  public override void DoVisit(AST_VarWrite ast)
  {
    if(ast.symbol is FieldSymbol fld)
    {
      string sf = StaticFieldOf(fld);
      if(sf != null)
      {
        Line(sf + " = " + AsAny(fld.type.Get(), FieldVal(fld, Pop())) + ";");
        return;
      }

      //NOTE: value pushed first, then the instance
      var inst = Pop();
      var val = Pop();
      Line(inst + "." + MemberName(fld) + " = " +
        AsAny(fld.type.Get(), FieldVal(fld, val)) + ";");
      return;
    }

    var vs = (VariableSymbol)ast.symbol;
    if(_enum_read != null)
    {
      _retyped[vs] = _enum_read;
      _enum_read = null;
    }

    if(_held.ContainsKey(vs))
    {
      Line(Name(vs) + " = " + Pop(vs.name) + ";");
      return;
    }
    if(_sm != null && !(vs is GlobalVariableSymbol))
    {
      string f = ast.is_decl || !Known(vs)
        ? SMField(TypeOfVar(vs), "v_" + Ident(vs.name), vs, true) : Name(vs);
      Line(f + " = " + AsAny(AnyOfVar(vs), Pop(vs.name)) + ";");
      return;
    }

    //NOTE: a lambda knows a captured variable by a symbol of its own, aliased to the name
    //      the enclosing scope gave it - writing one is an assignment, not a declaration,
    //      and declaring it instead loses every mutation the lambda makes
    bool aliased = _aliases.ContainsKey(vs);
    bool first = !aliased && !(vs is GlobalVariableSymbol) && !_locals.ContainsKey(vs);
    string nm = aliased || vs is GlobalVariableSymbol ? Name(vs) : DeclareLocal(vs);
    Line((ast.is_decl || first ? Mods(vs) + TypeOfVar(vs) + " " : "") + nm + " = " +
      AsAny(AnyOfVar(vs), Pop(vs.name)) + ";");
  }

  public override void DoVisit(AST_Inc ast) { Line(Name(ast.symbol) + "++;"); }
  public override void DoVisit(AST_Dec ast) { Line(Name(ast.symbol) + "--;"); }

  //NOTE: BHL lets a plain method implement a coro one declared by an interface. The caller
  //      still steps a Coro, so the interface is satisfied explicitly by one that is already
  //      finished - and explicitly, because the two differ only by a parameter with a default
  void EmitCoroAdapters(ClassSymbol cl)
  {
    //NOTE: a plain method overriding a coro one keeps the base's shape, and its own body is
    //      called from it
    foreach(var m in cl)
    {
      if(!(m is FuncSymbol own) || own.scope != cl)
        continue;

      var over = PlainOverOfCoro(own);
      if(over == null)
        continue;

      var ps = new List<string>();
      var names = new List<string>();
      for(int a = 0; a < own.GetTotalArgsNum(); ++a)
      {
        var arg = own.TryGetArg(a);
        names.Add(Name(arg));
        ps.Add(TypeOf(arg.type.Get()) + " " + Name(arg));
      }
      ps.Add(RT + ".Ret __ret = null");

      string call = MethodName(own) + "(" + string.Join(", ", names) + ")";
      var rt = own.GetReturnType();

      Line("public override " + RT + ".Coro " + Ident(own.name) +
        "(" + string.Join(", ", ps) + ")");
      Line("{");
      ++_indent;
      if(rt == Types.Void)
      {
        Line(call + ";");
        Line("return " + RT + ".Done();");
      }
      else if(TypedReturn(rt) != null)
        Line("return " + RT + ".DoneT(" + call + ");");
      else
        Line("return " + RT + ".Done(" + call + ");");
      --_indent;
      Line("}");
    }

    for(int i = 0; i < cl.implements.Count; ++i)
    {
      var itf = cl.implements[i] as InterfaceSymbol;
      if(itf == null)
        continue;

      foreach(var m in itf)
      {
        if(!(m is FuncSymbol want) || !want.attribs.HasFlag(FuncAttrib.Coro))
          continue;

        var own = cl.Resolve(want.name) as FuncSymbol;
        if(own == null || own.attribs.HasFlag(FuncAttrib.Coro))
          continue;

        var ps = new List<string>();
        var names = new List<string>();
        for(int a = 0; a < want.GetTotalArgsNum(); ++a)
        {
          var arg = want.TryGetArg(a);
          names.Add(Name(arg));
          ps.Add(TypeOf(arg.type.Get()) + " " + Name(arg));
        }
        ps.Add(RT + ".Ret __ret");

        string call = MethodName(own) + "(" + string.Join(", ", names) + ")";
        var rt = own.GetReturnType();

        Line(RT + ".Coro " + TypeOf(itf) + "." + MethodName(want) +
          "(" + string.Join(", ", ps) + ")");
        Line("{");
        ++_indent;
        if(rt == Types.Void)
        {
          Line(call + ";");
          Line("return " + RT + ".Done();");
        }
        else if(TypedReturn(rt) != null)
          Line("return " + RT + ".DoneT(" + call + ");");
        else
          Line("return " + RT + ".Done(" + call + ");");
        --_indent;
        Line("}");
      }
    }
  }

  //NOTE: an interface has no AST node, it lives only as a symbol
  void EmitInterfaces(IScope ns)
  {
    foreach(var s in (IEnumerable<Symbol>)ns)
    {
      //NOTE: namespaces are flattened into the one class, so an interface declared in one
      //      still has to be emitted - and one declared inside a class has no AST node of
      //      its own either, so it comes out here too, under its own name
      if(s is Namespace child)
      {
        EmitInterfaces(child);
        continue;
      }

      if(s is ClassSymbolScript holder)
      {
        EmitInterfaces(holder);
        continue;
      }

      if(!(s is InterfaceSymbolScript itf))
        continue;

      //NOTE: an interface may inherit others, and a class implementing it has to satisfy
      //      those too - which it only does if C# is told about them
      var bases = new List<string>();
      for(int i = 0; i < itf.inherits.Count; ++i)
        bases.Add(TypeOf(itf.inherits[i]));

      Line("public interface " + itf.name +
        (bases.Count > 0 ? " : " + string.Join(", ", bases) : ""));
      Line("{");
      ++_indent;
      foreach(var m in itf)
      {
        if(!(m is FuncSymbol f))
          continue;
        var ps = new List<string>();
        for(int i = 0; i < f.GetTotalArgsNum(); ++i)
        {
          var a = f.TryGetArg(i);
          ps.Add(TypeOf(a.type.Get()) + " " + Name(a));
        }

        if(f.attribs.HasFlag(FuncAttrib.Coro))
        {
          ps.Add(RT + ".Ret __ret = null");
          Line(RT + ".Coro " + f.name + "(" + string.Join(", ", ps) + ");");
          continue;
        }

        Line(TypeOf(f.GetReturnType()) + " " + f.name + "(" + string.Join(", ", ps) + ");");
      }
      --_indent;
      Line("}");
    }
  }

  //////////////////////////////// lambdas and func pointers

  //NOTE: emitted as a local before the expression that uses it, so its body can be written as
  //      statements. C# closures capture by reference, which is what the VM does too
  //NOTE: a coro lambda is a frame of its own, like a paral branch - it reaches the enclosing
  //      locals through __p, and the value is a delegate that makes one
  //shortcut: so it must not outlive the call that made it. drm's pattern - passing one to a
  //          native that runs it within the call - holds, a stored one wouldn't
  //NOTE: a coro lambda in a plain func has no frame to reach through, so whatever it captures
  //      by reference moves into a holder the func and the lambda both point at
  void OpenHolder(IAST body)
  {
    var candidates = new List<VariableSymbol>();
    CollectRefCaptures(body, candidates);

    //NOTE: a by reference capture only has to be one if something writes it after the lambda
    //      exists. Writing it once, where it's declared, means a copy is the same thing
    var held = new List<VariableSymbol>();
    foreach(var v in candidates)
    {
      if(IsRewritten(body, v))
        held.Add(v);
      else
        _copyable.Add(v);
    }

    if(held.Count == 0)
      return;

    string cls = "__Cap" + (_tmp++);
    _held_cls = cls;
    _holder = "__h" + (_tmp++);

    var sb = new StringBuilder();
    sb.Append(new string(' ', _cls_indent * 2)).Append("public class ").Append(cls).Append('\n');
    sb.Append(new string(' ', _cls_indent * 2)).Append("{\n");
    var taken = new HashSet<string>();
    foreach(var v in held)
    {
      //NOTE: two sibling scopes may both declare 'i', and they are different variables
      string f = "v_" + Ident(v.name);
      for(int i = 2; !taken.Add(f); ++i)
        f = "v_" + Ident(v.name) + "__" + i;

      sb.Append(new string(' ', (_cls_indent + 1) * 2))
        .Append("public ").Append(TypeOf(v.type.Get())).Append(' ').Append(f).Append(";\n");
      _held[v] = _holder + "." + f;
    }
    sb.Append(new string(' ', _cls_indent * 2)).Append("}\n");
    _pending.Add(sb.ToString());

    Line("var " + _holder + " = new " + cls + "();");
  }

  void CloseHolder()
  {
    _copyable.Clear();
    _held.Clear();
    _holder = null;
    _held_cls = null;
  }

  //NOTE: a declaration's own write doesn't count - the value is settled before any lambda
  //      could have been made
  static bool IsRewritten(IAST n, Symbol s)
  {
    return Contains(n, x =>
      (x is AST_VarWrite w && w.symbol == s && !w.is_decl) ||
      (x is AST_Inc i && i.symbol == s) ||
      (x is AST_Dec d && d.symbol == s));
  }

  static void CollectRefCaptures(IAST n, List<VariableSymbol> into)
  {
    if(n is AST_LambdaDecl lm && lm.symbol.signature.attribs.HasFlag(FuncSignatureAttrib.Coro))
    {
      foreach(var uv in lm.upvals)
        if(uv.mode != UpvalMode.COPY && !into.Contains(uv.upval))
          into.Add(uv.upval);
    }

    if(n is AST_Tree t)
      foreach(var c in t.children)
        CollectRefCaptures(c, into);
  }

  //NOTE: a local async func, which captures the enclosing locals the way a frame reached
  //      them through __p - and an explicit capture list is still a copy taken out here
  void EmitCoroLambdaAsync(AST_LambdaDecl ast)
  {
    var fs = ast.symbol;

    var copied = new Dictionary<Symbol, string>();
    foreach(var uv in ast.upvals)
    {
      if(uv.mode != UpvalMode.COPY)
        continue;
      string cp = "__cp" + (_tmp++);
      Line(TypeOf(uv.local.type.Get()) + " " + cp + " = " + Name(uv.upval) + ";");
      copied[uv.local] = cp;
    }

    var alias = new Dictionary<Symbol, string>(_aliases);
    foreach(var uv in ast.upvals)
      alias[uv.local] = copied.TryGetValue(uv.local, out var cp2) ? cp2 : Name(uv.upval);

    string name = "__lmb" + (_tmp++);

    var saved_exprs = _exprs;
    var saved_expr_types = _expr_types;
    var saved_alias = _aliases;
    var saved_breaks = _break_labels;
    var saved_conts = _cont_labels;
    bool was_coro = _in_coro;
    var was_ret = _ret_type;
    _exprs = new Stack<string>();
    _expr_types = new Stack<IType>();
    _aliases = alias;
    _break_labels = new Stack<string>();
    _cont_labels = new Stack<string>();
    _in_coro = true;
    _paral_esc.Push(null);
    _ret_type = fs.GetReturnType();

    var ps = new List<string>();
    var names = new List<string>();
    for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
    {
      var a = fs.TryGetArg(i);
      string n = DeclareLocal(a);
      ps.Add(TypeOf(a.type.Get()) + " " + n);
      names.Add(n);
    }

    //NOTE: written where it is used rather than as a method of its own - an async lambda
    //      cannot be a Func<Node> directly, since async wants a task like return, and
    //      Coro.Do is the step that turns the one into the other
    var saved_out = _out;
    int saved_indent = _indent;
    _out = new StringBuilder();
    Line("CoroLite.Coro.Do(async (" + string.Join(", ", ps) + ") =>");
    Line("{");
    ++_indent;
    //NOTE: a lambda is made now and run later - BHL's fiber runs the body on its first tick,
    //      where an async method runs to its first await the moment it is called. The yield
    //      is what puts the body back on the tick BHL would have run it on
    Line("await CoroLite.Coro.Yield();");
    Visit(ast.children[1]);
    CheckDrained("lambda");
    --_indent;
    Line("})");
    string body = _out.ToString().TrimEnd('\n');
    _out = saved_out;
    _indent = saved_indent;

    _paral_esc.Pop();
    _exprs = saved_exprs;
    _expr_types = saved_expr_types;
    _aliases = saved_alias;
    _break_labels = saved_breaks;
    _cont_labels = saved_conts;
    _in_coro = was_coro;
    _ret_type = was_ret;

    Push("(" + string.Join(", ", ps) + ") => " + body.TrimStart(), fs.signature);
  }

  void EmitCoroLambda(AST_LambdaDecl ast)
  {
    var fs = ast.symbol;

    //NOTE: an explicit capture list is a copy, anything else is by reference. A copy becomes
    //      a field of the frame, read once when it's made, so such a lambda needs no
    //      enclosing frame and may outlive the call - which is what start(..) does with one
    var copies = new List<AST_UpVal>();
    var refs = new List<AST_UpVal>();
    foreach(var uv in ast.upvals)
    {
      //NOTE: by reference in BHL, but nothing writes it again, so a copy is the same thing -
      //      and it saves the holder a plain func would otherwise need
      bool as_copy = uv.mode == UpvalMode.COPY ||
        (_sm == null && _copyable.Contains(uv.upval));
      (as_copy ? copies : refs).Add(uv);
    }

    bool via_holder = refs.Count > 0 && _sm == null;
    if(via_holder && _holder == null)
      throw new NotSupported("a coro lambda capturing by reference outside a coro func");

    var lam = new CoroSM();
    lam.cls = (_sm != null ? _sm.cls : "__L") + "_l" + (_tmp++);
    lam.own_return = true;
    lam.ret_typed = TypedReturn(fs.GetReturnType());
    lam.ret_type = fs.GetReturnType();
    lam.has_parent_ref = refs.Count > 0 && !via_holder;
    if(via_holder)
      lam.holder_cls = _held_cls;
    string mk = "__mk" + (_tmp++);

    var decls = new List<string>();
    var init = new List<string>();
    var ps = new List<string>();
    var call_args = new List<string>();

    if(lam.has_parent_ref)
    {
      decls.Add(_sm.cls + " __p");
      init.Add("__sm.__p = __p;");
      call_args.Add("this");
    }

    //NOTE: 'upval' is the symbol the enclosing scope knows, 'local' the one the lambda body
    //      uses - so the body's symbol is pointed at wherever the value actually lives
    var captured = new Dictionary<Symbol, string>();
    foreach(var uv in refs)
      captured[uv.local] = via_holder
        ? "__h." + (_held.TryGetValue(uv.upval, out var hn)
            ? hn.Substring(hn.IndexOf('.') + 1) : "v_" + Ident(uv.upval.name))
        : "__p." + Name(uv.upval);

    if(via_holder)
    {
      decls.Add(_held_cls + " __h");
      init.Add("__sm.__h = __h;");
      call_args.Add(_holder);
    }

    //NOTE: read where the lambda is made, not where the frame is - the delegate closes over
    //      this local, so a later write to the original doesn't reach it
    var copy_args = new List<string>();
    foreach(var uv in copies)
    {
      string c = "__c" + (_tmp++);
      Line("var " + c + " = " + Name(uv.upval) + ";");
      copy_args.Add(c);
    }

    var prev = _sm;
    _sm = lam;

    foreach(var uv in copies)
    {
      string f = SMField(TypeOf(uv.upval.type.Get()), "v_" + Ident(uv.local.name), uv.local, false);
      decls.Add(TypeOf(uv.local.type.Get()) + " " + f);
      init.Add("__sm." + f + " = " + f + ";");
    }

    foreach(var kv in captured)
      lam.names[kv.Key] = kv.Value;

    for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
    {
      var a = fs.TryGetArg(i);
      string f = SMField(TypeOf(a.type.Get()), "v_" + Ident(a.name), a, false);
      decls.Add(TypeOf(a.type.Get()) + " " + f);
      init.Add("__sm." + f + " = " + f + ";");
      ps.Add(TypeOf(a.type.Get()) + " " + f);
    }
    _sm = prev;

    EmitSMClass(lam, ast.children[1], decls, init, mk, _sm, "public static ", lam.cls,
      top: false);

    call_args.AddRange(copy_args);
    for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
      call_args.Add("v_" + Ident(fs.TryGetArg(i).name));

    Push("(" + string.Join(", ", ps) + ") => " +
      mk + "(" + string.Join(", ", call_args) + ")", fs.signature);
  }

  public override void DoVisit(AST_LambdaDecl ast)
  {
    var fs = ast.symbol;

    if(fs.signature.attribs.HasFlag(FuncSignatureAttrib.Coro))
    {
      if(Async)
        EmitCoroLambdaAsync(ast);
      else
        EmitCoroLambda(ast);
      return;
    }

    string name = "__lmb" + (_tmp++);
    //NOTE: a lambda made by a module level initializer sits in the class body, not in any
    //      method - so it is a static of its own, declared before the variable that uses it
    string lmb_mods = _in_body ? "" : "public static ";

    //NOTE: declared first, because a parameter shadowing an enclosing local is renamed and
    //      the signature has to say the name the body will use
    var ps = new List<string>();
    for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
    {
      var a = fs.TryGetArg(i);
      ps.Add(TypeOf(a.type.Get()) + " " + DeclareLocal(a));
    }

    //NOTE: an explicit capture list is a copy taken where the lambda is made - a C# closure
    //      would share the variable instead, and a later write would be seen inside
    var copied = new Dictionary<Symbol, string>();
    foreach(var uv in ast.upvals)
    {
      if(uv.mode != UpvalMode.COPY)
        continue;
      string cp = "__cp" + (_tmp++);
      Line(TypeOf(uv.local.type.Get()) + " " + cp + " = " + Name(uv.upval) + ";");
      copied[uv.local] = cp;
    }

    //NOTE: written where it is used, unless it belongs to the class body - a module level
    //      initializer has no method to sit in
    bool inline_lmb = _in_body;
    var saved_out_l = _out;
    int saved_indent_l = _indent;
    if(inline_lmb)
      _out = new StringBuilder();

    Line((inline_lmb ? "((" + TypeOf(fs.signature) + ")((" : lmb_mods +
      TypeOf(fs.signature) + " " + name + " = (") +
      string.Join(", ", ps) + ") =>");
    Line("{");
    ++_indent;

    //NOTE: resolved out here, where the enclosing names still mean something
    var alias = new Dictionary<Symbol, string>(_aliases);
    foreach(var uv in ast.upvals)
      alias[uv.local] = copied.TryGetValue(uv.local, out var cp2) ? cp2 : Name(uv.upval);

    bool was_coro = _in_coro;
    var was_ret = _ret_type;
    //NOTE: its own stack - the body is emitted inline, and whatever the caller already pushed
    //      for the surrounding call must not be reachable from inside it
    var saved_exprs = _exprs;
    var saved_expr_types = _expr_types;
    var saved_alias = _aliases;
    var saved_breaks = _break_labels;
    var saved_conts = _cont_labels;
    bool was_plain = _in_plain_lambda;
    _exprs = new Stack<string>();
    _expr_types = new Stack<IType>();
    _aliases = alias;
    _break_labels = new Stack<string>();
    _cont_labels = new Stack<string>();
    _in_coro = false;
    _in_plain_lambda = true;
    _paral_esc.Push(null);
    _ret_type = fs.GetReturnType();
    Visit(ast.children[1]);
    CheckDrained("lambda");
    _in_plain_lambda = was_plain;
    _paral_esc.Pop();
    _cont_labels = saved_conts;
    _break_labels = saved_breaks;
    _aliases = saved_alias;
    _exprs = saved_exprs;
    _expr_types = saved_expr_types;
    _in_coro = was_coro;
    _ret_type = was_ret;

    --_indent;

    if(inline_lmb)
    {
      Line("}))");
      string lbody = _out.ToString().TrimEnd('\n');
      _out = saved_out_l;
      _indent = saved_indent_l;
      Push(lbody.TrimStart(), fs.signature);
      return;
    }

    Line("};");

    Push(name, fs.signature);
  }

  public override void DoVisit(AST_GetFuncAddr ast)
  {
    var fs = (FuncSymbol)ast.symbol;

    //NOTE: a coro's method carries a Ret the delegate knows nothing about, and a method
    //      group won't convert past an optional parameter - a lambda calls it instead
    if(fs.signature.attribs.HasFlag(FuncSignatureAttrib.Coro))
    {
      var ps = new List<string>();
      for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
        ps.Add("__a" + i);

      Push("((" + TypeOf(fs.signature) + ")((" + string.Join(", ", ps) + ") => " +
        FnName(fs) + "(" + string.Join(", ", ps) + ")))");
      return;
    }

    //NOTE: a native is no C# method of this class at all - it runs through the stack, so
    //      its address is a delegate that does the same
    if(fs is FuncSymbolNative nfa)
    {
      var ps = new List<string>();
      var names = new List<string>();
      for(int i = 0; i < nfa.GetTotalArgsNum(); ++i)
      {
        var a = nfa.TryGetArg(i);
        names.Add("__a" + i);
        ps.Add(TypeOf(a.type.Get()) + " __a" + i);
      }

      string fp = "__fp" + (_tmp++);
      Line(TypeOf(fs.signature) + " " + fp + " = (" + string.Join(", ", ps) + ") =>");
      Line("{");
      ++_indent;
      for(int i = 0; i < nfa.GetTotalArgsNum(); ++i)
        PushNative(nfa.TryGetArg(i).type.Get(), names[i]);
      Line(RT + ".Natives.Call(" + NativeField(nfa) + ", " +
        new FuncArgsInfo(nfa.GetTotalArgsNum()).bits + "u);");

      var frt = nfa.GetReturnType();
      if(frt != Types.Void)
        Line("return " + ReadNativeValue(frt) + ";");
      --_indent;
      Line("};");

      Push(fp, fs.signature);
      return;
    }

    //NOTE: a method group needs the target type spelled out to become a delegate here
    Push("((" + TypeOf(fs.signature) + ")" + FnName(fs) + ")");
  }

  public override void DoVisit(AST_CallFuncPtrVar ast)
  {
    EmitPtrCall(ast, Name(ast.symbol), ((VariableSymbol)ast.symbol).type.Get() as FuncSignature);
  }

  public override void DoVisit(AST_CallFuncPtr ast)
  {
    //NOTE: the pointer was pushed by a preceding sibling, under the args
    var sig = (ast.symbol as ITyped)?.GetIType() as FuncSignature;
    if(sig == null)
      throw new NotSupported("calling a func pointer of unknown signature");

    VisitChildren(ast);

    int n = sig.arg_types.Count;
    var args = new string[n];
    for(int i = n - 1; i >= 0; --i)
      args[i] = Pop();

    string call = Pop() + "(" + string.Join(", ", args) + ")";

    //NOTE: a pointer held in a field is still a pointer - calling a coro through one hands
    //      back a frame to step, not the value
    if(sig.attribs.HasFlag(FuncSignatureAttrib.Coro))
    {
      EmitDriveCoro(call, sig.return_type.Get());
      return;
    }

    if(sig.return_type.Get() == Types.Void)
      Line(call + ";");
    else
      Push(call);
  }

  void EmitPtrCall(AST_Tree ast, string target, FuncSignature sig)
  {
    if(sig == null)
      throw new NotSupported("calling something that isn't a func pointer");

    VisitChildren(ast);

    int n = sig.arg_types.Count;
    var args = new string[n];
    for(int i = n - 1; i >= 0; --i)
      args[i] = Pop();

    string call = target + "(" + string.Join(", ", args) + ")";

    if(sig.attribs.HasFlag(FuncSignatureAttrib.Coro))
    {
      EmitDriveCoro(call, sig.return_type.Get());
      return;
    }

    if(sig.return_type.Get() == Types.Void)
      Line(call + ";");
    else
      Push(call);
  }

  //NOTE: one place that says how a value goes onto the native stack
  void PushNative(IType t, string expr)
  {
    string push = PushOf(t);
    if(push != null)
    {
      Line(RT + ".Natives." + push + "(" + AsAny(t, expr) + ");");
      return;
    }

    if(IsStruct(t))
    {
      Line(RT + ".Natives.PushStruct<" + TypeOf(t) + ">(" + expr + ", " + TypeRef(t) + ");");
      return;
    }

    //NOTE: spelled out rather than inferred - the expression may be a bare null
    if(t is ArrayTypeSymbol parr)
    {
      Line(RT + ".Natives.PushList<" + TypeOf(parr.item_type.Get()) + ">(" +
        expr + ", " + TypeRef(t) + ");");
      return;
    }

    Line(RT + ".Natives.PushObj(" + expr + ", " + TypeRef(t) + ");");
  }

  //NOTE: a native takes its instance off the stack like an argument, pushed first
  void PushSelfAndArgs(FuncSymbolNative nfs, string inst, string[] args)
  {
    PushNative((IType)nfs.scope, inst);
    for(int i = 0; i < args.Length; ++i)
      PushNative(nfs.TryGetArg(i).type.Get(), args[i]);
  }

  //NOTE: a coro native has no frame class of its own - the VM's coroutine is ticked through
  //      the borrowed ExecState and leaves its result on the stack like any other native
  //NOTE: the native as a plain object - Init takes the arguments it would have popped,
  //      Exec says whether it is still running and hands a value back through an out,
  //      Cleanup ends it. The yield between ticks is the only CoroLite in sight
  void EmitNativeCoroDirect(FuncSymbolNative nfs, uint cargs_bits, NativeManifest.Entry e)
  {
    //NOTE: Init may want the VM's state first, which shifts every cast by one - the same
    //      offset a self-first native has
    bool wants_exec = e.casts != null && e.casts.Length > 0 &&
      e.casts[0] == NativeManifest.THE_EXEC;

    var call = new List<string>(Narrow(CollectArgs(nfs, cargs_bits), e, wants_exec ? 1 : 0));
    if(wants_exec)
      call.Insert(0, RT + ".Natives.exec");

    string co = "__nc" + (_tmp++);
    Line("var " + co + " = new " + e.type + "();");
    Line(co + ".Init(" + string.Join(", ", call) + ");");

    if(e.ret == null)
    {
      Line("while(" + co + ".Exec())");
      ++_indent;
      Line("await CoroLite.Coro.Yield();");
      --_indent;
      Line(co + ".Cleanup();");
      return;
    }

    string res = "__nr" + (_tmp++);
    Line(e.ret + " " + res + ";");
    Line("while(" + co + ".Exec(out " + res + "))");
    ++_indent;
    Line("await CoroLite.Coro.Yield();");
    --_indent;
    Line(co + ".Cleanup();");
    Push(res);
  }

  void EmitNativeCoro(FuncSymbolNative nfs, uint cargs_bits)
  {
    //NOTE: the driver is a Node, so awaiting it is all the stepping there is to do
    if(Async && _in_coro)
    {
      Line("await " + RT + ".Natives.MakeCoro(" + NativeField(nfs) + ", " +
        cargs_bits + "u);");
      return;
    }

    if(_sm == null)
      throw new NotSupported("calling a coro native from a plain func");

    string co = SMField(RT + ".Coro", "__co" + (_tmp++), null, false);
    _sm.children.Add(co);
    Line(co + " = " + RT + ".Natives.MakeCoro(" + NativeField(nfs) + ", " + cargs_bits + "u);");

    string st = SMSuspend();
    Line("__L" + st + ": ;");
    Line("if(" + co + ".MoveNext()) { __state = " + st + "; return true; }");
    Line(co + ".Dispose(); " + co + " = null;");
  }

  //NOTE: the same stepping a direct coro call does, over a frame that came from elsewhere
  void EmitDriveCoro(string make, IType ret)
  {
    if(Async && _in_coro)
    {
      if(ret == Types.Void)
      {
        Line("await " + make + ";");
        return;
      }
      string dv = "__v" + (_tmp++);
      Line("var " + dv + " = await " + make + ";");
      if(ret is TupleType dtup)
      {
        for(int i = dtup.Count; i-- > 0;)
          Push(dv + ".Item" + (i + 1));
        return;
      }
      Push(dv);
      return;
    }

    if(_sm == null)
      throw new NotSupported("calling a coro from a plain func");

    string co = SMField(RT + ".Coro", "__co" + (_tmp++), null, false);
    _sm.children.Add(co);
    Line(co + " = " + make + ";");

    string st = SMSuspend();
    Line("__L" + st + ": ;");
    Line("if(" + co + ".MoveNext()) { __state = " + st + "; return true; }");

    string v = null;
    if(ret != Types.Void)
    {
      v = SMField(TypeOf(ret), "__v" + (_tmp++), null, false);
      Line(v + " = " + CoroResult(ret, co, false) + ";");
    }
    Line(co + ".Dispose(); " + co + " = null;");

    if(v != null)
      Push(v);
  }

  //////////////////////////////// classes and arrays

  public override void DoVisit(AST_ClassDecl ast)
  {
    var cl = ast.symbol;

    var bases = new List<string>();
    if(cl.super_class != null)
      bases.Add(cl.super_class.name);
    for(int i = 0; i < cl.implements.Count; ++i)
      bases.Add(cl.implements[i].name);

    bool was_sub = _in_subclass;
    _in_subclass = cl.super_class != null;
    string was_cls = _cls_name;
    var was_cls_sym = _cls_sym;
    _cls_name = cl.name;
    _cls_sym = cl;

    Line("public class " + cl.name + (bases.Count > 0 ? " : " + string.Join(", ", bases) : ""));
    Line("{");
    ++_indent;

    foreach(var m in cl)
    {
      //NOTE: an inherited field is already declared on the base
      if(m is VariableSymbol f && !(m is FuncSymbol) && m.scope == cl)
        Line("public " + (f.IsStatic() ? "static " : "") + TypeOf(f.type.Get()) + " " +
          Name(f) + ";");
    }

    bool was_method = _in_method;
    _in_method = true;
    VisitChildren(ast);
    _in_method = was_method;

    EmitCoroAdapters(cl);
    _in_subclass = was_sub;
    _cls_name = was_cls;
    _cls_sym = was_cls_sym;

    --_indent;
    Line("}");
  }

  public override void DoVisit(AST_New ast)
  {
    Push("new " + TypeOf(ast.type) + "()", ast.type);
  }

  public override void DoVisit(AST_Index ast)
  {
    //NOTE: pushed by preceding siblings: the value too, when it's a write
    var idx = Pop();
    var cont = Pop();
    //NOTE: what an element is, which a cast out of an 'any' one needs to know
    var elem = (_popped_type as ArrayTypeSymbol)?.item_type.Get() ??
      (_popped_type as MapTypeSymbol)?.val_type.Get();

    //NOTE: a BHL int is a long, and C#'s List indexer wants an int - a map key is whatever
    //      its key type is and must be left alone
    string at = cont + "[" + (ast.is_map ? idx : "(int)" + idx) + "]";

    if(ast.is_write)
      Line(at + " = " + AsAny(elem, Pop()) + ";");
    else
      Push(at, elem);
  }

  public override void DoVisit(AST_CallMethod ast)
  {
    VisitChildren(ast);

    var fs = (FuncSymbol)ast.symbol;
    var args = CollectArgs(fs, ast.cargs_bits);

    //NOTE: the instance was pushed before the args
    var inst = Pop();

    if(fs.attribs.HasFlag(FuncAttrib.Coro) && fs is FuncSymbolNative nco)
    {
      PushSelfAndArgs(nco, inst, args);
      EmitNativeCoro(nco, ast.cargs_bits);

      if(nco.GetReturnType() != Types.Void)
        Push(ReadNativeValue(nco.GetReturnType()));
      return;
    }

    if(fs.attribs.HasFlag(FuncAttrib.Coro))
    {
      if(_sm == null)
        throw new NotSupported("calling a coro method from a plain func");

      //NOTE: typed as the base, since which frame class comes back depends on the override
      string co = SMField(RT + ".Coro", "__co" + (_tmp++), null, false);
      _sm.children.Add(co);
      Line(co + " = " + inst + "." + MethodName(fs) +
        "(" + string.Join(", ", args.Concat(new string[] { "__ret: null" })) + ");");

      string st = SMSuspend();
      Line("__L" + st + ": ;");
      Line("if(" + co + ".MoveNext()) { __state = " + st + "; return true; }");

      string v = null;
      if(fs.GetReturnType() != Types.Void)
      {
        var rt = fs.GetReturnType();
        v = SMField(TypeOf(rt), "__v" + (_tmp++), null, false);
        Line(v + " = " + CoroResult(rt, co, false) + ";");
      }
      Line(co + ".Dispose(); " + co + " = null;");

      if(v != null)
        Push(v);
      return;
    }

    //NOTE: the manifest says how the call is spelled, not just which member it is. A built in
    //      native like an array's Add isn't in there and its name is already the C# one
    var e = EntryOf(fs);
    args = Narrow(args, e);

    //NOTE: BHL's int is a long and List<T> takes an int index - the same narrowing an
    //      indexer gets. Only these two take one; Add and IndexOf take the item
    if(fs.scope is ArrayTypeSymbol && args.Length > 0 &&
       (fs.name == "RemoveAt" || fs.name == "Insert"))
      args[0] = "(int)(" + args[0] + ")";

    //NOTE: a native method the manifest says nothing about may be bound to anything the
    //      host wrote - it goes through the stack, where the binding runs as written
    if(fs is FuncSymbolNative plain_nat && e == null &&
       !(fs.scope is ArrayTypeSymbol) && !(fs.scope is MapTypeSymbol) &&
       !(fs.scope is StringSymbol) && MapKV(fs.scope as IType) == null &&
       fs.scope != Types.Type && fs.scope is IType)
    {
      PushSelfAndArgs(plain_nat, inst, args);
      Line(RT + ".Natives.Call(" + NativeField(plain_nat) + ", " + ast.cargs_bits + "u);");

      var nrt = plain_nat.GetReturnType();
      if(nrt == Types.Void)
        return;
      if(nrt is TupleType ntup)
      {
        var vals = new List<string>();
        for(int i = 0; i < ntup.Count; ++i)
          vals.Add(ReadNativeValue(ntup[i].Get()));
        for(int i = ntup.Count; i-- > 0;)
          Push(vals[i]);
        return;
      }
      Push(ReadNativeValue(nrt));
      return;
    }

    //NOTE: and the pair C#'s Current hands back is not a tuple
    if(fs.name == "Current" && MapKV(fs.scope as IType) is TupleType ckv)
    {
      string pt = "KeyValuePair<" + TypeOf(ckv[0].Get()) + ", " + TypeOf(ckv[1].Get()) + ">";
      string pv = "__kv" + (_tmp++);
      if(_sm != null)
        pv = SMField(pt, pv, null, false);
      Line((_sm != null ? "" : pt + " ") + pv + " = " + inst + ".Current;");
      Push(pv + ".Value");
      Push(pv + ".Key");
      return;
    }

    //NOTE: BHL's own containers are named for BHL - these are the members C# spells its own
    //      way, the rest carry the same name
    if(fs.scope is MapTypeSymbol && args.Length == 1 && fs.name == "Contains")
    {
      Push("(" + inst + ".ContainsKey(" + args[0] + "))");
      return;
    }
    if(fs.scope is MapTypeSymbol && args.Length == 1 && fs.name == "TryGet")
    {
      PushTuple(RT + ".TryGet(" + inst + ", " + args[0] + ")",
        (TupleType)fs.GetReturnType());
      return;
    }
    if(fs.scope is MapTypeSymbol && args.Length == 2 && fs.name == "Add")
    {
      //NOTE: BHL's Add takes the last value for a key it already has, C#'s Add throws
      Line(inst + "[" + args[0] + "] = " + args[1] + ";");
      return;
    }
    if(fs.scope is ArrayTypeSymbol && args.Length == 1 && fs.name == "At")
    {
      Push(inst + "[(int)(" + args[0] + ")]");
      return;
    }

    //NOTE: a string's At is C#'s indexer and BHL hands back a string, not a char
    if(fs.scope is StringSymbol && fs.name == "At")
    {
      Push(inst + "[(int)(" + args[0] + ")].ToString()");
      return;
    }

    string call;
    switch(e?.KindOrDefault ?? NativeManifest.Kind.Member)
    {
      case NativeManifest.Kind.SelfArg:
        //NOTE: the instance is the first argument of a static helper, so the arguments line
        //      up with the parameters from one onwards
        call = e.type + "." + e.member +
          "(" + string.Join(", ", new[] { inst }.Concat(Narrow(args, e, 1))) + ")";
        break;

      case NativeManifest.Kind.Static:
        call = e.type + "." + e.member + "(" + string.Join(", ", Narrow(args, e)) + ")";
        break;

      case NativeManifest.Kind.Op:
        if(args.Length != 2)
          throw new NotSupported("an operator taking " + args.Length + " args");
        call = "(" + args[0] + " " + e.member + " " + args[1] + ")";
        break;

      case NativeManifest.Kind.Coro:
        throw new NotSupported("a coroutine native");

      default:
        call = inst + "." + (e?.member ?? MethodName(fs)) + "(" + string.Join(", ", args) + ")";
        break;
    }

    if(fs.GetReturnType() == Types.Void)
      Line(call + ";");
    else if(fs.GetReturnType() is TupleType mtup)
      PushTuple(call, mtup);
    else
      Push(AsBhl(fs.GetReturnType(), call, e?.ret != null));
  }

  public override void DoVisit(AST_JsonArr ast)
  {
    var items = new List<string>();
    var nodes = new List<IAST>();
    IAST last = null;
    for(int i = 0; i < ast.children.Count; ++i)
    {
      //NOTE: an add marker consumes the value the preceding child pushed
      if(ast.children[i] is AST_JsonArrAddItem)
      {
        items.Add(Pop());
        nodes.Add(last);
      }
      else
      {
        Visit(ast.children[i]);
        last = ast.children[i];
      }
    }
    if(ast.children.Count > 0)
    {
      items.Add(Pop());
      nodes.Add(last);
    }

    if((ast.type as ArrayTypeSymbol)?.item_type.Get() == Types.Any)
      for(int i = 0; i < items.Count; ++i)
      {
        //NOTE: an object needs the BHL type to tag its Val with, which only the item's own
        //      type can say - the numbers and strings carry it themselves
        var st = StaticTypeOf(nodes[i]);
        items[i] = st != null && st != Types.Any && PushOf(st) == null
          ? RT + ".ToVal(" + items[i] + ", " + TypeRef(st) + ")"
          : RT + ".ToVal(" + items[i] + ")";
      }

    Push("new " + TypeOf(ast.type) + "() { " + string.Join(", ", items) + " }");
  }

  public override void DoVisit(AST_JsonArrAddItem ast) {}

  //NOTE: a scalar rides the Val itself, anything else needs the BHL type symbol to tag or
  //      read it - the same runtime ref typeof() uses. A script class is still out: the body
  //      holds a generated C# class and the VM wants its own ValList, which is a module
  //      registering itself as a binding rather than a crossing
  static bool SeamScalar(IType t)
  {
    return t == Types.Int || t == Types.Float || t == Types.Bool || t == Types.String ||
           t is EnumSymbolNative || t is EnumSymbolScript;
  }

  bool CanCrossSeam(IType t)
  {
    if(t == Types.Any || SeamScalar(t))
      return true;
    if(t is ArrayTypeSymbol arr)
      return SeamScalar(arr.item_type.Get()) || arr.item_type.Get() == Types.Any;
    //NOTE: a native class is the real C# type on both sides, so the Val just carries it
    return t is ClassSymbolNative || t is InterfaceSymbolNative;
  }

  //NOTE: the names the body is called with, read off the VM's stack. Args were pushed left
  //      to right, so they come back the other way
  List<string> EmitSeamArgs(FuncSymbol fs)
  {
    var names = new List<string>();
    for(int i = fs.GetTotalArgsNum() - 1; i >= 0; --i)
    {
      string nm = "__a" + i;
      names.Insert(0, nm);
      Line(SeamPop(fs.TryGetArg(i).type.Get(), nm));
    }
    return names;
  }

  bool SeamCrossable(FuncSymbol fs)
  {
    if(!_vm_seam || _in_method)
      return false;

    var ret = fs.GetReturnType();
    if(ret != Types.Void && !CanCrossSeam(ret))
      return false;

    for(int i = 0; i < fs.GetTotalArgsNum(); ++i)
    {
      var a = fs.TryGetArg(i);
      if(a.is_ref || !CanCrossSeam(a.type.Get()))
        return false;
    }

    return !fs.signature.attribs.HasFlag(FuncSignatureAttrib.VariadicArgs);
  }

  //NOTE: a coro the VM can drive: it steps the generated state machine one MoveNext per tick
  //      and says RUNNING while there is more, which is the whole of ICoroutine's protocol.
  //      The result leaves through the frame rather than the stack, so it is pushed at the end
  void EmitCoroValSeam(FuncSymbol fs)
  {
    if(!SeamCrossable(fs))
      return;

    var ret = fs.GetReturnType();
    string cls = "__vm_sm_" + FnName(fs);

    Line("");
    Line("class " + cls + " : bhl.Coroutine");
    Line("{");
    ++_indent;
    Line("public " + RT + ".Coro __sm;");
    Line("");
    Line("public override void Tick(bhl.VM.ExecState exec)");
    Line("{");
    ++_indent;
    Line("if(__sm.MoveNext())");
    ++_indent;
    Line("exec.status = bhl.BHS.RUNNING;");
    --_indent;
    if(ret != Types.Void)
    {
      Line("else");
      ++_indent;
      Line(SeamPush(ret, CoroResult(ret, "__sm", false)));
      --_indent;
    }
    --_indent;
    Line("}");
    Line("");
    Line("public override void Destruct(bhl.VM.ExecState exec)");
    Line("{");
    ++_indent;
    Line("__sm.Dispose();");
    Line("__sm = null;");
    --_indent;
    Line("}");
    --_indent;
    Line("}");

    Line("");
    Line("public static bhl.Coroutine " + "__vm_" + FnName(fs) +
         "(bhl.VM.ExecState exec, bhl.FuncArgsInfo args_info)");
    Line("{");
    ++_indent;
    var names = EmitSeamArgs(fs);
    Line("var __c = new " + cls + "();");
    Line("__c.__sm = " + FnName(fs) + "(" +
         string.Join(", ", names.Concat(new string[] { "__ret: null" })) + ");");
    Line("return __c;");
    --_indent;
    Line("}");
  }

  //reads one argument off the VM's stack into what the body expects
  string SeamPop(IType t, string nm)
  {
    if(t == Types.Any)
      return "var " + nm + " = exec.stack.Pop();";

    if(t == Types.Int || t is EnumSymbolNative || t is EnumSymbolScript)
      return "var " + nm + " = (long)exec.stack.PopRelease().num;";
    if(t == Types.Float)
      return "var " + nm + " = exec.stack.PopRelease().num;";
    if(t == Types.Bool)
      return "var " + nm + " = exec.stack.PopRelease().bval;";
    if(t == Types.String)
      return "var " + nm + " = exec.stack.PopRelease().str;";

    if(t is ArrayTypeSymbol)
      return "var " + nm + " = " + RT + ".Natives.PopListFrom<" +
        TypeOf(((ArrayTypeSymbol)t).item_type.Get()) + ">(exec, " + TypeRef(t) + ");";

    //NOTE: the Val is released after the object is taken out of it, as a binding does
    return "var " + nm + "__v = exec.stack.Pop(); var " + nm + " = (" + TypeOf(t) + ")" +
      nm + "__v.obj; " + nm + "__v._refc?.Release();";
  }

  //leaves what the body returned where the VM expects it
  string SeamPush(IType t, string expr)
  {
    if(t == Types.Any)
      return "exec.stack.Push(" + expr + ");";

    if(t == Types.Int || t is EnumSymbolNative || t is EnumSymbolScript)
      return "exec.stack.Push(bhl.Val.NewInt(" + expr + "));";
    if(t == Types.Float)
      return "exec.stack.Push(bhl.Val.NewFlt(" + expr + "));";
    if(t == Types.Bool)
      return "exec.stack.Push(bhl.Val.NewBool(" + expr + "));";
    if(t == Types.String)
      return "exec.stack.Push(bhl.Val.NewStr(" + expr + "));";

    if(t is ArrayTypeSymbol)
      return RT + ".Natives.PushListTo(exec, " + expr + ", " + TypeRef(t) + ");";

    return "exec.stack.Push(bhl.Val.NewObj(" + expr + ", " + TypeRef(t) + "));";
  }

  //NOTE: what lets the VM call a compiled func: it speaks a Val stack, the body speaks plain
  //      C#, and this marshals between them. The shape is a binding's - so a compiled module
  //      can register itself the way a native one does. Only emitted where every type crosses
  //      cleanly; the rest keep their plain entry point and nothing else
  //NOTE: off unless asked for - a seam names bhl.Val and bhl.VM, and emitted code otherwise
  //      depends on nothing of ours
  bool _vm_seam;

  void EmitValSeam(FuncSymbol fs)
  {
    if(_in_coro || !SeamCrossable(fs))
      return;

    var ret = fs.GetReturnType();

    Line("");
    Line("public static bhl.Coroutine " + "__vm_" + FnName(fs) +
         "(bhl.VM.ExecState exec, bhl.FuncArgsInfo args_info)");
    Line("{");
    ++_indent;

    var names = EmitSeamArgs(fs);

    string call = FnName(fs) + "(" + string.Join(", ", names) + ")";
    if(ret == Types.Void)
      Line(call + ";");
    else
      Line(SeamPush(ret, call));

    Line("return null;");
    --_indent;
    Line("}");
  }

  //NOTE: '?.' short circuits out of the middle of a chain, and the emitter builds a chain as
  //      one C# expression - there is nowhere to jump from. Doing it properly means emitting
  //      a temp per link and nesting the ifs, which is a chain restructure rather than a case
  //      here, so the spike says so instead of emitting something that looks right
  public override void DoVisit(AST_NullCondChain ast)
  {
    throw new NotSupported("'?.'");
  }

  public override void DoVisit(AST_NullCondJump ast)
  {
    throw new NotSupported("'?.'");
  }

  //////////////////////////////// expressions

  public override void DoVisit(AST_Literal ast)
  {
    switch(ast.type)
    {
      //NOTE: with an L, because a BHL int is a long and C# would do the arithmetic of a
      //      constant expression in int and overflow
      case ConstType.INT:  Push(((long)ast.nval).ToString() + "L", Types.Int); break;
      case ConstType.FLT:  Push(ast.nval.ToString(System.Globalization.CultureInfo.InvariantCulture) + "d"); break;
      case ConstType.BOOL: Push(ast.nval == 1 ? "true" : "false"); break;
      //NOTE: a BHL string may hold newlines and backslashes, which can't go into the source
      //      as they are
      case ConstType.STR:  Push(Quote(ast.sval)); break;
      //NOTE: a native class may be a C# struct, which no null fits - 'default' is the one
      //      spelling that works for both and takes its type from where it lands
      case ConstType.NIL:  Push("default"); break;
      default: throw new NotSupported("literal " + ast.type);
    }
  }

  static string Quote(string s)
  {
    var sb = new StringBuilder(s.Length + 2);
    sb.Append('"');
    foreach(var c in s)
    {
      switch(c)
      {
        case '\\': sb.Append("\\\\"); break;
        case '"':  sb.Append("\\\""); break;
        case '\n': sb.Append("\\n"); break;
        case '\r': sb.Append("\\r"); break;
        case '\t': sb.Append("\\t"); break;
        case '\0': sb.Append("\\0"); break;
        default: sb.Append(c); break;
      }
    }
    sb.Append('"');
    return sb.ToString();
  }

  static string OpOf(EnumBinaryOp op)
  {
    switch(op)
    {
      case EnumBinaryOp.ADD: return "+";
      case EnumBinaryOp.SUB: return "-";
      case EnumBinaryOp.MUL: return "*";
      case EnumBinaryOp.DIV: return "/";
      case EnumBinaryOp.MOD: return "%";
      case EnumBinaryOp.GT:  return ">";
      case EnumBinaryOp.GTE: return ">=";
      case EnumBinaryOp.LT:  return "<";
      case EnumBinaryOp.LTE: return "<=";
      case EnumBinaryOp.EQ:
      case EnumBinaryOp.EQ_SCLR:
      case EnumBinaryOp.EQ_STR: return "==";
      case EnumBinaryOp.AND: return "&&";
      case EnumBinaryOp.OR:  return "||";
      case EnumBinaryOp.BIT_AND: return "&";
      case EnumBinaryOp.BIT_OR:  return "|";
      case EnumBinaryOp.CONCAT:  return "+";
      default: throw new NotSupported("operator " + op);
    }
  }

  //NOTE: enough of an expression's type to tell a struct from a class - expressions are kept
  //      as strings, so it is read back off the AST
  static IType StaticTypeOf(IAST n)
  {
    if(n is AST_Interim it && it.children.Count == 1)
      return StaticTypeOf(it.children[0]);
    if(n is AST_Literal lit)
    {
      switch(lit.type)
      {
        case ConstType.INT:  return Types.Int;
        case ConstType.FLT:  return Types.Float;
        case ConstType.BOOL: return Types.Bool;
        case ConstType.STR:  return Types.String;
        default: return null;
      }
    }
    if(n is AST_VarRead vr)
      return (vr.symbol as VariableSymbol)?.type.Get();
    if(n is AST_TypeCast tc)
      return tc.type;
    if(n is AST_New nw)
      return nw.type;
    if(n is AST_CallMethod cm)
      return (cm.symbol as FuncSymbol)?.GetReturnType();
    if(n is AST_CallFunc cf)
      return (cf.symbol as FuncSymbol)?.GetReturnType();
    return null;
  }

  static bool IsNil(IAST n)
  {
    if(n is AST_Interim it && it.children.Count == 1)
      return IsNil(it.children[0]);
    return n is AST_Literal l && l.type == ConstType.NIL;
  }

  //NOTE: a native class the manifest or the symbol says is a C# struct
  bool IsStruct(IType t)
  {
    if(t is INativeType nt && nt.GetNativeType() != null)
      return nt.GetNativeType().IsValueType;

    if(_manifest == null || !(t is Symbol sym))
      return false;
    var e = _manifest.Find(ScopeExtensions.GetFullTypePath(sym).ToString());
    return e != null && e.KindOrDefault == NativeManifest.Kind.Type && e.val_type;
  }

  public override void DoVisit(AST_BinaryOpExp ast)
  {
    VisitChildren(ast);
    var rhs = Pop();
    var lhs = Pop();

    //NOTE: a struct has no null to compare against and no operator== to do it with, so the
    //      unset it stands for is its default value
    if((ast.type == EnumBinaryOp.EQ || ast.type == EnumBinaryOp.EQ_SCLR) &&
       ast.children.Count == 2)
    {
      bool nil_lhs = IsNil(ast.children[0]);
      var other = StaticTypeOf(ast.children[nil_lhs ? 1 : 0]);

      //NOTE: an 'any' is a Val, and whether it holds anything is a question for the Val
      if((nil_lhs || IsNil(ast.children[1])) && other == Types.Any)
      {
        Push("(" + RT + ".IsNull(" + (nil_lhs ? rhs : lhs) + "))");
        return;
      }

      if((nil_lhs || IsNil(ast.children[1])) && other != null && IsStruct(other))
      {
        Push("(" + (nil_lhs ? rhs : lhs) + ".Equals(default(" + TypeOf(other) + ")))");
        return;
      }
    }

    Push("(" + lhs + " " + OpOf(ast.type) + " " + rhs + ")");
  }

  public override void DoVisit(AST_UnaryOpExp ast)
  {
    VisitChildren(ast);
    var v = Pop();
    Push(ast.type == EnumUnaryOp.NOT ? "(!" + v + ")" : "(-" + v + ")");
  }

  public override void DoVisit(AST_TypeCast ast)
  {
    VisitChildren(ast);
    var v = Pop();
    var t = TypeOf(ast.type);
    //NOTE: 'base.m()' lowers to a forced cast of 'this' to the super class, and a C# call on
    //      it would dispatch virtually right back to the override. A plain method could say
    //      'base.m()', but a coro one has its body in a frame class that isn't the class at
    //      all, so there is nothing there to say it with yet
    if(ast.force_type && ast.type is ClassSymbol && v == ThisRef())
      throw new NotSupported("a base call");
    //NOTE: casting out of an 'any' is unpacking the Val, not a C# cast. The operand's type
    //      is read off the AST when it is a child, and off the value otherwise - a cast in a
    //      chain takes what a preceding sibling pushed
    var from = (ast.children.Count == 1 ? StaticTypeOf(ast.children[0]) : null) ?? _popped_type;

    //NOTE: an explicit widening of a typed container is the same thing the implicit one is,
    //      and just as impossible here - see AsAny
    if(IsAnyContainer(ast.type) && from != null && !IsAnyContainer(from) &&
       (from is ArrayTypeSymbol || from is MapTypeSymbol))
      throw new NotSupported("widening a typed container to an 'any' one");
    if(from == Types.Any && ast.type != Types.Any)
    {
      Push(
        //NOTE: '(string)' of an any is a conversion of whatever it holds, not a read of its
        //      string
        ast.type == Types.String ? RT + ".ToStr(" + v + ")" :
        ast.type == Types.Bool ? "(" + v + ").bval" :
        ast.type == Types.Int ? "(long)(" + v + ").num" :
        ast.type == Types.Float ? "(" + v + ").num" :
        "((" + t + ")(" + v + ").obj)");
      return;
    }

    //NOTE: BHL's (bool) of a number is whether it is zero, which C# won't cast
    if(ast.type == Types.Bool && from != null && (from == Types.Int || from == Types.Float))
    {
      Push("((" + v + ") != 0)");
      return;
    }

    //NOTE: BHL's (string) converts, C#'s cast from a number doesn't compile
    //NOTE: widening into an 'any' is a conversion, not a cast
    Push(
      t == "string" ? RT + ".ToStr(" + v + ")" :
      t == "bhl.Val" ? RT + ".ToVal(" + v + ")" :
      "((" + t + ")" + v + ")");
  }

  public override void DoVisit(AST_CallFunc ast)
  {
    if(ast.symbol is FuncSymbolNative nfs)
    {
      EmitNativeCall(nfs, ast, ast.cargs_bits);
      return;
    }

    if(!(ast.symbol is FuncSymbolScript fs))
      throw new NotSupported("native calls");

    VisitChildren(ast);

    var args = CollectArgs(fs, ast.cargs_bits);

    if(fs.attribs.HasFlag(FuncAttrib.Coro))
    {
      //NOTE: a coro func is awaited, which is all a coro call is in this style
      if(Async)
      {
        var art = fs.GetReturnType();

        //NOTE: a callee that fell back is a frame, not an async coro - it is a node all the
        //      same, so awaiting it steps it, but its value comes off the frame
        if(_frames_funcs.Contains(fs))
        {
          string fr = "__f" + (_tmp++);
          Line("var " + fr + " = " + FnName(fs) + "(" +
            string.Join(", ", args.Concat(new string[] { "__ret: null" })) + ");");
          Line("await " + fr + ";");
          if(art == Types.Void)
          {
            Line(fr + ".Dispose();");
            return;
          }
          string fv = "__v" + (_tmp++);
          Line("var " + fv + " = " + CoroResult(art, fr, true) + ";");
          Line(fr + ".Dispose();");
          if(art is TupleType ftup)
          {
            for(int i = ftup.Count; i-- > 0;)
              Push(fv + ".Item" + (i + 1));
            return;
          }
          Push(fv);
          return;
        }

        string acall = "await " + FnName(fs) + "(" + string.Join(", ", args) + ")";
        if(art == Types.Void)
        {
          Line(acall + ";");
          return;
        }
        string av = "__v" + (_tmp++);
        Line("var " + av + " = " + acall + ";");
        //NOTE: BHL's several return values are a C# tuple, and each one is pushed in turn
        if(art is TupleType atup)
        {
          for(int i = atup.Count; i-- > 0;)
            Push(av + ".Item" + (i + 1));
          return;
        }
        Push(av);
        return;
      }

      if(_sm == null)
        throw new NotSupported("calling a coro from a plain func");

      //NOTE: a [BhlCoroutine] native has no frame of ours to step - driving one means its
      //      own Init/Exec/Cleanup, and which C# class that is only the bindings generator
      //      knows (NativeManifest.Kind.Coro)
      if(!_sm_cls.ContainsKey(fs))
        throw new NotSupported("a call to the native coro '" + fs.name + "'");

      //NOTE: the callee's frame class is known, so this steps it without going through
      //      IEnumerator and reads its result off the frame - no Ret in sight
      string co = SMField(_sm_cls[fs], "__co" + (_tmp++), null, false);
      //NOTE: a cancelled parent has to dispose whatever it was waiting on
      _sm.children.Add(co);

      //NOTE: by name, since a skipped default before it leaves the position ambiguous
      args = args.Concat(new string[] { "__ret: null" }).ToArray();
      Line(co + " = " + FnName(fs) + "(" + string.Join(", ", args) + ");");

      string st = SMSuspend();
      Line("__L" + st + ": ;");
      Line("if(" + co + ".MoveNext()) { __state = " + st + "; return true; }");

      //NOTE: the value has to be copied out before Dispose, the next call reuses the frame
      var crt = fs.GetReturnType();
      string v = null;
      if(crt != Types.Void)
      {
        v = SMField(TypeOf(crt), "__v" + (_tmp++), null, false);
        Line(v + " = " + CoroResult(crt, co, true) + ";");
      }
      Line(co + ".Dispose(); " + co + " = null;");

      if(crt is TupleType ctup2)
      {
        for(int i = ctup2.Count; i-- > 0;)
          Push(v + ".Item" + (i + 1));
        return;
      }

      if(v != null)
        Push(v);
      return;
    }

    var call = FnName(fs) + "(" + string.Join(", ", args) + ")";
    if(fs.GetReturnType() == Types.Void)
      Line(call + ";");
    else if(fs.GetReturnType() is TupleType tup)
      PushTuple(call, tup);
    else
      Push(call);
  }

  //NOTE: args go onto the borrowed stack in declaration order, which is the order the binding
  //      pops them off in reverse - exactly what the VM's CallNative does
  void EmitNativeCall(FuncSymbolNative nfs, AST_Tree ast, uint cargs_bits)
  {
    VisitChildren(ast);

    //NOTE: the given args are not the first N declared ones - a default may sit among them,
    //      and the type to push with belongs to the declared position
    var info = new FuncArgsInfo(cargs_bits);
    int n = info.CountArgs();
    int total = nfs.GetTotalArgsNum();
    int required = nfs.GetRequiredArgsNum();

    var at = new List<IType>();
    for(int i = 0; i < total && at.Count < n; ++i)
    {
      int d = i - required;
      if(d >= 0 && info.IsDefaultArgUsed(d))
        continue;
      at.Add(nfs.TryGetArg(i).type.Get());
    }

    for(int i = 0; i < total; ++i)
      if(nfs.TryGetArg(i).is_ref)
        throw new NotSupported("a native taking a ref argument");

    //NOTE: when the manifest says what the symbol is in C# there is nothing to marshal - the
    //      generated code just calls it. The defaults the stack would have left to the binding
    //      are filled here instead, which is what CollectArgs is for
    var mi = _manifest?.Find(nfs.name);
    if(mi != null && mi.KindOrDefault == NativeManifest.Kind.Func)
    {
      string call = mi.type + "." + mi.member + "(" +
        string.Join(", ", Narrow(CollectArgs(nfs, cargs_bits), mi)) + ")";
      if(nfs.GetReturnType() == Types.Void)
        Line(call + ";");
      else if(nfs.GetReturnType() is TupleType ftup)
        PushTuple(call, ftup);
      else
        Push(AsBhl(nfs.GetReturnType(), call, mi.ret != null));
      return;
    }

    //NOTE: a [BhlCoroutine] is Init/Exec/Cleanup in C# - driving it that way needs no VM,
    //      no stack and no symbol, which is the whole point of a port
    var co_mi = _manifest?.Find(nfs.name);
    if(Async && _in_coro && co_mi != null &&
       co_mi.KindOrDefault == NativeManifest.Kind.Coro && co_mi.names != null)
    {
      EmitNativeCoroDirect(nfs, cargs_bits, co_mi);
      return;
    }

    var args = new string[n];
    for(int i = n - 1; i >= 0; --i)
      args[i] = Pop();

    for(int i = 0; i < n; ++i)
    {
      PushNative(i < at.Count ? at[i] : nfs.TryGetArg(i).type.Get(), args[i]);
    }

    if(nfs.attribs.HasFlag(FuncAttrib.Coro))
      EmitNativeCoro(nfs, cargs_bits);
    else
      Line(RT + ".Natives.Call(" + NativeField(nfs) + ", " + cargs_bits + "u);");

    var rt = nfs.GetReturnType();
    if(rt == Types.Void)
      return;

    //NOTE: several values come off the stack the way a script func leaves them - the first
    //      one popped is the first one written
    if(rt is TupleType tup)
    {
      var vals = new List<string>();
      for(int i = 0; i < tup.Count; ++i)
        vals.Add(ReadNativeValue(tup[i].Get()));
      for(int i = tup.Count; i-- > 0;)
        Push(vals[i]);
      return;
    }

    Push(ReadNativeValue(rt));
  }

  //NOTE: read out immediately - the next native call reuses the stack slot
  string ReadNativeValue(IType t)
  {
    string v = "__nv" + (_tmp++);
    if(_sm != null)
      v = SMField(TypeOf(t), v, null, false);

    string pop = PopOf(t);
    string read = pop != null
      ? RT + ".Natives." + pop + "()"
      : IsStruct(t)
        ? RT + ".Natives.PopStruct<" + TypeOf(t) + ">()"
        : t is ArrayTypeSymbol arr
          ? RT + ".Natives.PopList<" + TypeOf(arr.item_type.Get()) + ">(" + TypeRef(t) + ")"
          : "((" + TypeOf(t) + ")" + RT + ".Natives.PopObj())";
    //NOTE: the stack hands back a double, and an int or an enum is a long on this side
    if(TypeOf(t) == "long")
      read = "(long)" + read;

    if(_sm != null)
      Line(v + " = " + read + ";");
    else
      Line(TypeOf(t) + " " + v + " = " + read + ";");
    return v;
  }

  //NOTE: pushed so that popping gives Item1 first, which is the order the writes expect
  void PushTuple(string call, TupleType tup)
  {
    string v = "__mr" + (_tmp++);
    if(_sm != null)
      v = SMField(TypeOf(tup), v, null, false);

    Line((_sm != null ? "" : "var ") + v + " = " + call + ";");
    for(int i = tup.Count; i-- > 0;)
      Push(v + ".Item" + (i + 1));
  }

  public override void DoVisit(AST_PopValue ast)
  {
    if(_exprs.Count == 0)
      return;

    //NOTE: a call made for its side effect - BHL drops the value off its stack, C# has to be
    //      told to make the call at all. Only a call is a statement, and anything else here
    //      has emitted its own lines already and left a name behind
    string v = Uncast(Pop());
    if(v.EndsWith(")") && !v.StartsWith("("))
    {
      Line(v + ";");
      return;
    }

    //NOTE: a bare name means the work is already emitted - a native call and a coro both
    //      leave their result in a temp. Anything else would be a value going missing
    if(!System.Text.RegularExpressions.Regex.IsMatch(v, @"^[A-Za-z_][\w.]*$"))
      throw new NotSupported("a discarded value that isn't a call: '" + v + "'");
  }

  //NOTE: a cast around a call is still a call, and C# won't take a cast as a statement - a
  //      discarded value has no use for one anyway
  static string Uncast(string v)
  {
    if(!v.StartsWith("((") || !v.EndsWith("))"))
      return v;

    int close = v.IndexOf(')', 1);
    if(close < 0)
      return v;

    string type = v.Substring(2, close - 2);
    foreach(char c in type)
      if(!char.IsLetterOrDigit(c) && ".,_<>[] ".IndexOf(c) < 0)
        return v;

    //NOTE: the cast's own closing paren is the last char. What is left has to read as a call
    //      of its own - an operand glued to the cast never does, the operators carry spaces
    string rest = v.Substring(close + 1, v.Length - close - 2);
    return type.Length > 0 && rest.Length > 0 && (char.IsLetter(rest[0]) || rest[0] == '_')
      ? rest : v;
  }

  //////////////////////////////// everything else is out of scope for the slice



  public override void DoVisit(AST_Paral ast)    { EmitParal(ast, true); }
  public override void DoVisit(AST_ParalAll ast) { EmitParal(ast, false); }

  void EmitParal(AST_Tree ast, bool first_wins)
  {
    if(Async)
    {
      EmitParalAsync(ast, first_wins);
      return;
    }

    if(_sm == null)
      throw new NotSupported("paral outside a coro func");
    EmitParalSM(ast, first_wins);
  }

  //NOTE: a break belongs to the nearest loop and a return to the nearest func, so neither
  //      escapes while one of those is still between it and the branch
  static bool Escapes(IAST n, int loops)
  {
    if(n is AST_Break)
      return loops == 0;
    if(n is AST_Return)
      return true;
    //a func or a lambda written inside the branch returns from itself
    if(n is AST_FuncDecl || n is AST_LambdaDecl)
      return false;

    if(n is AST_While || n is AST_DoWhile)
      ++loops;

    if(n is AST_Tree t)
    {
      foreach(var ch in t.children)
      {
        if(Escapes(ch, loops))
          return true;
      }
    }
    return false;
  }

  //NOTE: a branch is a local async func, which captures the enclosing locals the way a
  //      branch frame reached them through __p - and Paral is what composes them
  void EmitParalAsync(AST_Tree ast, bool first_wins)
  {
    if(!_in_coro)
      throw new NotSupported("paral outside a coro func");

    //NOTE: in C# a return leaves the branch, never the func it is written in - which is
    //      what BHL means by it, so one that would escape goes through a flag instead
    bool escapes = false;
    foreach(var ch in ast.children)
      escapes |= Escapes(ch, 0);

    ParalEscape esc = null;
    if(escapes)
    {
      esc = new ParalEscape() {
        brk = "__pbrk" + (_tmp++),
        req = "__preq" + (_tmp++),
        val = "__pval" + (_tmp++),
      };
      Line("bool " + esc.brk + " = false;");
      Line("bool " + esc.req + " = false;");
      if(_ret_type != null && _ret_type != Types.Void)
        Line(TypeOf(_ret_type) + " " + esc.val + " = default(" + TypeOf(_ret_type) + ");");
    }

    var branches = new List<string>();
    for(int i = 0; i < ast.children.Count; ++i)
    {
      var saved_out_b = _out;
      int saved_indent_b = _indent;
      //NOTE: emptied so a break inside the branch is known to be one that escapes it
      var saved_breaks_b = _break_labels;
      var saved_conts_b = _cont_labels;
      _break_labels = new Stack<string>();
      _cont_labels = new Stack<string>();
      _paral_esc.Push(esc);
      _out = new StringBuilder();

      Line("CoroLite.Coro.Do(async () =>");
      Line("{");
      ++_indent;
      //NOTE: a branch is made where Paral is built and run when Paral first ticks it - an
      //      async method would run to its first await at the call instead, which is a step
      //      ahead of where BHL has it, and for 'paral' a branch BHL never reaches at all
      Line("await CoroLite.Coro.Yield();");
      Visit(ast.children[i]);
      --_indent;
      Line("})");

      string b = _out.ToString().TrimEnd('\n');
      _paral_esc.Pop();
      _break_labels = saved_breaks_b;
      _cont_labels = saved_conts_b;
      _out = saved_out_b;
      _indent = saved_indent_b;
      branches.Add(b.TrimStart());
    }

    Line("await CoroLite.Paral." + (first_wins ? "Any" : "All") +
      "(" + string.Join(", ", branches) + ");");

    if(esc != null)
    {
      Line("if(" + esc.req + ")");
      ++_indent;
      Line(_ret_type == null || _ret_type == Types.Void
        ? "return;" : "return " + esc.val + ";");
      --_indent;
      Line("if(" + esc.brk + ")");
      ++_indent;
      Line(_break_labels.Count > 0 && _break_labels.Peek() != null
        ? "goto " + _break_labels.Peek() + ";" : "break;");
      --_indent;
    }
  }
  //NOTE: each branch is a frame of its own, reaching the enclosing locals through __p. The
  //      driver is written out inline - a shared one would need an array per run
  void EmitParalSM(AST_Tree ast, bool first_wins)
  {
    if(_in_defer)
      throw new NotSupported("a paral inside a defer of a coro func");

    //NOTE: where a branch's break lands, taken here because the branches are emitted with
    //      stacks of their own
    string outer_break = _break_labels.Count > 0 ? _break_labels.Peek() : null;

    var brs = new List<string>();
    for(int i = 0; i < ast.children.Count; ++i)
    {
      var br = new CoroSM();
      br.cls = _sm.cls + "_b" + (_tmp++);
      string mk = "__mk" + (_tmp++);

      br.has_parent_ref = true;
      EmitSMClass(br, ast.children[i],
        new List<string>() { _sm.cls + " __p" },
        new List<string>() { "__sm.__p = __p;" },
        mk, _sm, "public static ", br.cls, top: false);

      string f = SMField(br.cls, "__br" + (_tmp++), null, false);
      _sm.children.Add(f);
      brs.Add(f);
      Line(f + " = " + mk + "(this);");
    }

    string st = SMSuspend();
    string end = "__par" + (_tmp++) + "e";

    Line("__L" + st + ": ;");
    if(first_wins)
    {
      //NOTE: the first branch to finish ends the paral, the rest are disposed below and
      //      their defers run as they unwind. A branch that returned has finished too
      foreach(var f in brs)
      {
        Line("if(!" + f + ".MoveNext()) goto " + end + ";");
        //NOTE: a branch that returned or broke ends the paral there and then, before the
        //      branches after it get their turn - which is what the VM does
        Line("if(" + Root() + "__req || " + Root() + "__brk) goto " + end + ";");
      }
      Line("__state = " + st + "; return true;");
    }
    else
    {
      //NOTE: a finished branch is disposed and nulled on the spot, the paral ends when the
      //      last one is gone - or sooner, if one of them returned
      foreach(var f in brs)
      {
        Line("if(" + f + " != null && !" + f + ".MoveNext()) { " + f + ".Dispose(); " + f + " = null; }");
        Line("if(" + Root() + "__req || " + Root() + "__brk) goto " + end + ";");
      }
      Line("if(" + string.Join(" && ", brs.Select(f => f + " == null")) + ") goto " + end + ";");
      Line("__state = " + st + "; return true;");
    }

    Line(end + ": ;");
    foreach(var f in brs)
      Line("if(" + f + " != null) { " + f + ".Dispose(); " + f + " = null; }");
    //NOTE: propagates out of a nested paral one level per driver until it reaches the func
    Line("if(" + Root() + "__req) goto __done;");
    if(outer_break != null)
      Line("if(" + Root() + "__brk) { " + Root() + "__brk = false; goto " + outer_break + "; }");
  }

  //NOTE: handled by EmitBlock, which needs to see it in its block's context
  public override void DoVisit(AST_Defer ast)        { throw new NotSupported("defer outside a block"); }


  public override void DoVisit(AST_TypeAs ast)
  {
    VisitChildren(ast);
    string v = Pop();

    //NOTE: an 'any' is a Val, and C# can't ask one whether it is a Foo
    var as_from = (ast.children.Count == 1 ? StaticTypeOf(ast.children[0]) : null) ?? _popped_type;
    if(as_from == Types.Any)
    {
      Push(RT + ".As<" + TypeOf(ast.type) + ">(" + v + ")");
      return;
    }

    Push("(" + v + " as " + TypeOf(ast.type) + ")");
  }
  public override void DoVisit(AST_TypeIs ast)
  {
    VisitChildren(ast);
    string v = Pop();
    //NOTE: an 'any' is a Val, and C#'s 'is' would ask what the Val is rather than what it
    //      holds - which is always no
    if(ast.children.Count == 1 && StaticTypeOf(ast.children[0]) == Types.Any)
      Push(RT + ".Is(" + v + ", " + TypeRef(ast.type) + ")");
    else
      Push("(" + v + " is " + TypeOf(ast.type) + ")");
  }
  //NOTE: the VM pushes the type symbol itself, so this does too - the field is filled by
  //      __BindNatives, since generated code has no symbols of its own
  public override void DoVisit(AST_Typeof ast)
  {
    Push(TypeRef(ast.type));
  }




  public override void DoVisit(AST_JsonObj ast)
  {
    //NOTE: the VM sets each field on the instance it keeps on the stack, which is C#'s
    //      object initializer
    var inits = new List<string>();
    foreach(var c in ast.children)
    {
      var pair = (AST_JsonPair)c;
      VisitChildren(pair);
      //NOTE: a native class keeps its own member names, only a script one is prefixed
      var fld = (ast.type as ClassSymbol)?.Resolve(pair.name) as FieldSymbol;
      string member = fld != null ? MemberName(fld) : "v_" + Ident(pair.name);
      string val = Pop();
      inits.Add(member + " = " + (fld != null ? FieldVal(fld, val) : val));
    }
    Push("new " + TypeOf(ast.type) + "() { " + string.Join(", ", inits) + " }");
  }


  public override void DoVisit(AST_JsonMap ast)
  {
    //NOTE: a pair pushes its key then its value, and an add marker consumes one pair - the
    //      last one has no marker of its own
    int before = _exprs.Count;
    var map = ast.type as MapTypeSymbol;
    var pairs = new List<string>();

    void Take()
    {
      var v = Pop();
      var k = Pop();
      //NOTE: an index initializer rather than an Add, because BHL lets a literal repeat a
      //      key and takes the last one, where Add would throw
      pairs.Add("[" + AsAny(map?.key_type.Get(), k) + "] = " +
        AsAny(map?.val_type.Get(), v));
    }

    foreach(var c in ast.children)
    {
      if(c is AST_JsonMapAddItem)
        Take();
      else
        Visit(c);
    }
    while(_exprs.Count >= before + 2)
      Take();

    Push("new " + TypeOf(ast.type) + "() { " + string.Join(", ", pairs) + " }");
  }
  public override void DoVisit(AST_JsonMapAddItem ast) {}
  public override void DoVisit(AST_JsonPair ast) { VisitChildren(ast); }
}

}
