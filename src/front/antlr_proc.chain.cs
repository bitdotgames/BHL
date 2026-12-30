#if (BHL_PARSER || UNITY_EDITOR)

using System.Collections.Generic;
using Antlr4.Runtime.Tree;


namespace bhl
{

public partial class ANTLR_Processor
{
  // Encapsulates the mutable cursor state for walking a single chain expression.
  // Created on the stack per chain evaluation; never stored or boxed.
  ref struct ExpChainWalker
  {
    readonly ANTLR_Processor _proc;
    readonly ExpChain _chain;
    readonly bool _write;
    readonly bool _yielded;

    ITerminalNode _curr_name;
    IScope        _scope;
    bool          _narrowed;
    IType         _curr_type;
    Symbol        _curr_symb;
    int           _offset;
    bool          _paren_is_var;

    internal IType CurrType => _curr_type;

    internal ExpChainWalker(ANTLR_Processor proc, ExpChain chain, IType currType, bool write, bool yielded, IScope rootScope)
    {
      _proc     = proc;
      _chain    = chain;
      _write    = write;
      _yielded  = yielded;
      _curr_type = currType;
      _curr_name = null;
      _curr_symb = null;
      _offset   = 0;
      _scope    = rootScope ?? (chain.IsGlobalNs ? proc.ns : proc.curr_scope);
      _narrowed = false;
      _paren_is_var = false;
    }

    // Minimal constructor for processing only chain items (lambda-tail case).
    internal ExpChainWalker(ANTLR_Processor proc, IType currType, bool write)
    {
      _proc     = proc;
      _chain    = default;
      _write    = write;
      _yielded  = false;
      _curr_type = currType;
      _curr_name = null;
      _curr_symb = null;
      _offset   = 0;
      _scope    = proc.curr_scope;
      _narrowed = false;
      _paren_is_var = false;
    }

    internal bool Walk(ref IType type)
    {
      if(_chain.paren_exp_ctx != null)
      {
        if(_proc.TryVisit(_chain.paren_exp_ctx))
        {
          _curr_type = _proc.Annotate(_chain.paren_exp_ctx).eval_type;
          _paren_is_var = IsStoredVar(_proc.PeekAST());
        }
      }

      _curr_name = _chain.name_ctx?.NAME();

      _proc.PushAST(new AST_Interim());

      if(_curr_name != null && !WalkHead())
      {
        _proc.PopAST();
        return false;
      }

      if(!WalkItems(_chain.items))
      {
        _proc.PopAST();
        return false;
      }

      if(!WalkLeftoverName())
      {
        _proc.PopAST();
        return false;
      }

      var chain_ast = _proc.PeekAST();
      _proc.PopAST();

      _proc.ValidateChainCall(_chain.ctx, 0, chain_ast.children, _yielded);
      _proc.PeekAST().AddChildren(chain_ast);

      type = _curr_type;
      return true;
    }

    bool WalkHead()
    {
      var nameText = _curr_name.GetText();

      if(nameText == "this" || nameText == "base")
        _proc.LSP_AddSemanticToken(_curr_name, SemanticToken.Keyword);

      var name_symb = _scope.ResolveWithFallback(nameText);

      ApplyBaseCall(ref name_symb);

      if(name_symb == null)
      {
        _proc.AddError(_curr_name, "symbol '" + _curr_name.GetText() + "' not resolved",
          GetFollowingMemberNames(_chain.items));
        return false;
      }

      ApplyNamespaceOffset(ref name_symb);

      if(name_symb is IType type_symb)
        _curr_type = type_symb;
      else if(name_symb is ITyped typed)
        _curr_type = typed.GetIType();
      else
        _curr_type = null;

      if(_curr_type == null)
      {
        _proc.AddError(_curr_name, $"'{_curr_name.GetText()}' cannot be used as an expression");
        return false;
      }

      return true;
    }

    // The '.member' names immediately following the chain's root (stops at the first item
    // that isn't a plain member access, e.g. call args or an array index) - e.g. for
    // 'std.io.WriteLine("x")' this returns ["io", "WriteLine"].
    static List<string> GetFollowingMemberNames(ExpChainItems items)
    {
      List<string> names = null;
      for(int i = 0; i < items.Count; i++)
      {
        if(items.At(i) is not bhlParser.MemberAccessContext macc || macc.NAME() == null)
          break;
        names ??= new List<string>();
        names.Add(macc.NAME().GetText());
      }
      return names;
    }

    void ApplyBaseCall(ref Symbol name_symb)
    {
      if(_curr_name.GetText() != "base" || !(_proc.PeekFuncDecl()?.scope is ClassSymbol cs))
        return;

      if(cs.super_class == null)
      {
        _proc.AddError(_curr_name, "no base class found");
        return;
      }

      name_symb = cs.super_class;
      _scope    = cs.super_class;

      if(_chain.items.Count > _offset && _chain.items.At(_offset) is bhlParser.CallArgsContext ctor_args)
      {
        if(_chain.ctx != _proc.base_ctor_call)
          _proc.AddError(_curr_name, "base(..) is only allowed as the first statement of a constructor");
        else
        {
          _proc.AddBaseCtorCall(_chain.ctx, ctor_args);
          _proc.LSP_SetSymbol(_curr_name, _proc.FindAnnotated(ctor_args)?.lsp_symbol);
        }
        ++_offset;
        _curr_name = null;
        return;
      }

      if(_chain.items.Count <= _offset)
      {
        _proc.AddError(_curr_name, "bad base call");
        return;
      }

      var macc = _chain.items.At(_offset) as bhlParser.MemberAccessContext;
      if(macc == null)
      {
        _proc.AddError(_chain.items.At(_offset), "bad base call");
        return;
      }

      _curr_name = macc.NAME();
      ++_offset;

      var func_decl = _proc.PeekFuncDecl();
      _proc.PeekAST().AddChild(new AST_VarRead(_curr_name.Symbol.Line, func_decl.Resolve("this")));
      _proc.PeekAST().AddChild(new AST_TypeCast(cs.super_class, force_type: true, line_num: _curr_name.Symbol.Line));
    }

    void ApplyNamespaceOffset(ref Symbol name_symb)
    {
      if(!(name_symb is Namespace ns) || _chain.items.Count == 0)
        return;

      // Root name is itself a namespace (e.g. 'Unit' in 'Unit.Foo') — highlight it as such
      // so it reads distinctly from a class name or a variable, and annotate it so hover/
      // go-to-definition/find-refs work on it (WalkItem, which normally does this, is
      // bypassed for namespace segments — they're resolved inline in this loop instead).
      _proc.LSP_AddSemanticToken(_curr_name, SemanticToken.Namespace);
      _proc.LSP_SetSymbol(_curr_name, ns);

      _scope = ns;
      for(_offset = 0; _offset < _chain.items.Count; )
      {
        var macc = _chain.items.At(_offset) as bhlParser.MemberAccessContext;
        if(macc == null || macc.NAME() == null)
        {
          _proc.AddError(_chain.items.At(_offset), "bad chain call");
          return;
        }

        name_symb = _scope.ResolveWithFallback(macc.NAME().GetText());
        if(name_symb == null)
        {
          _proc.AddError(macc.NAME(), "symbol '" + macc.NAME().GetText() + "' not resolved");
          return;
        }

        _curr_name = macc.NAME();
        ++_offset;

        if(name_symb is Namespace name_ns)
        {
          // Intermediate segment is also a namespace (e.g. the middle part of 'a.b.Foo')
          _proc.LSP_AddSemanticToken(_curr_name, SemanticToken.Namespace);
          _proc.LSP_SetSymbol(_curr_name, name_ns);
          _scope = name_ns;
        }
        else
          break;
      }
    }

    internal bool WalkItems(ExpChainItems items)
    {
      //NOTE: a name is resolved with fallback to the enclosing scopes only while nothing has
      //      narrowed the scope yet. A namespace prefix eaten by the head already narrowed it
      //      (that's what _offset means), and so does every member access from here on -
      //      past either, a name must be found in that scope or not at all
      _narrowed = _offset > 0;

      for(int c = _offset; c < items.Count; ++c)
      {
        var item    = items.At(c);
        bool is_last = c == items.Count - 1;

        if(item is bhlParser.CallArgsContext cargs)
        {
          WalkItem(cargs, null, cargs.Start.Line, write: false, is_root: !_narrowed);
          _curr_name = null;
        }
        else if(item is bhlParser.ArrAccessContext arracc)
        {
          WalkItem(null, arracc, arracc.Start.Line, write: _write && is_last, is_root: !_narrowed);
          _curr_name = null;
        }
        else if(item is bhlParser.MemberAccessContext macc)
        {
          ClassSymbol class_symb = null;
          if(_curr_name != null)
          {
            WalkItem(null, null, macc.Start.Line, write: false, is_root: !_narrowed);
            class_symb = _curr_symb as ClassSymbol;
          }
          else
            _curr_symb = null;

          if(macc.QDOT() != null)
          {
            if(!_proc.null_cond_allowed)
            {
              _proc.AddError(macc, "'?.' is only allowed in a call statement");
              return false;
            }
            if(Types.IsValueType(_curr_type))
            {
              _proc.AddError(macc,
                $"'{_curr_type.GetName()}' is a value type, it is never null");
              return false;
            }
            _proc.PeekAST().AddChild(new AST_NullCondJump(macc.Start.Line));
          }

          _scope = (_curr_type is TypeParamType tp ? tp.Interface : _curr_type) as IScope;
          if(!(_scope is IInstantiable) && !(_scope is EnumSymbol))
          {
            _proc.AddError(macc, $"type '{_curr_type?.GetName() ?? "?"}' does not support member access");
            return false;
          }

          if(macc.NAME() == null)
          {
            _proc.AddError(macc, "incomplete parsing context");
            return false;
          }

          if(!CheckStaticInstanceAccess(macc, class_symb))
            return false;

          _curr_name = macc.NAME();
          _narrowed = true;
        }
        else
          throw new System.Exception("Unhandled chain item");
      }

      return true;
    }

    // Consolidated from four separate if-blocks: error if static-access-mode != member-is-static.
    //NOTE: a chain can end on a name nothing consumed ('..().x'), resolved only once the
    //      items are done. Walk() and the lambda tail both reach here, the latter used to
    //      skip it and leave the name unresolved with the type stuck at the lambda's result
    internal bool WalkLeftoverName()
    {
      if(_curr_name == null)
        return true;

      var place = _curr_name;
      WalkItem(null, null, _curr_name.Symbol.Line, _write,
        is_leftover: true, is_root: !_narrowed);

      //NOTE: a method reached as a slot rather than called: assigning to one is meaningless
      if(_curr_symb is FuncSymbol && _scope is ClassSymbol && _write)
      {
        _proc.AddError(place, "invalid assignment");
        return false;
      }

      return true;
    }

    bool CheckStaticInstanceAccess(bhlParser.MemberAccessContext macc, ClassSymbol class_symb)
    {
      bool is_via_class = class_symb != null;
      //NOTE: related only - a member access must find the name on the type itself or one it
      //      inherits. Falling back to the enclosing scopes found unrelated globals and then
      //      reported them as a static/instance mismatch rather than as not resolved
      var member = _scope.ResolveRelatedOnly(macc.NAME().GetText());

      if(member is FuncSymbol fs)
      {
        bool is_static = fs.attribs.HasFlag(FuncAttrib.Static);
        if(!is_via_class && is_static)
        {
          _proc.AddError(macc, "calling static method on instance is forbidden");
          return false;
        }
        if(is_via_class && !is_static)
        {
          _proc.AddError(macc, "calling instance method as static is forbidden");
          return false;
        }
      }
      else if(member is FieldSymbol fld)
      {
        bool is_static = fld.attribs.HasFlag(FieldAttrib.Static);
        if(!is_via_class && is_static)
        {
          _proc.AddError(macc, "accessing static field on instance is forbidden");
          return false;
        }
        if(is_via_class && !is_static)
        {
          _proc.AddError(macc, "accessing instance attribute as static is forbidden");
          return false;
        }
      }

      return true;
    }

    //whether the last value is a variable itself and not a copy: of a field, an item, a result
    static bool IsStoredVar(AST_Tree ast)
    {
      return ast.children.Count > 0 &&
             ast.children[ast.children.Count - 1] is AST_VarRead { symbol: VariableSymbol vs } &&
             (vs is not FieldSymbol || (vs.IsStatic() && vs.scope is ClassSymbolScript));
    }

    //NOTE: a member of Stack<int> is declared with T
    IType ActualType(IType member_type)
    {
      return Generics.Substitute(member_type, Generics.GetClassTypeArgs(_scope as IType));
    }

    void WalkItem(
      bhlParser.CallArgsContext cargs,
      bhlParser.ArrAccessContext arracc,
      int line,
      bool write,
      bool is_leftover = false,
      bool is_root = false
    )
    {
      AST_Call ast = null;

      if(_curr_name != null)
      {
        var nameText  = _curr_name.GetText();
        var name_symb = is_root
          ? _scope.ResolveWithFallback(nameText)
          : _scope.ResolveRelatedOnly(nameText);

        if(name_symb == null)
        {
          _proc.AddError(_curr_name, "symbol '" + nameText + "' not resolved");
          _curr_symb = null;
          return;
        }

        _proc.LSP_SetSymbol(_curr_name, name_symb);

        var prev_symb = _curr_symb;
        _curr_symb     = name_symb;

        var var_symb  = name_symb as VariableSymbol;
        var func_symb = name_symb as FuncSymbol;

        if(cargs != null)
        {
          if(var_symb is FieldSymbol && !(var_symb.type.Get() is FuncSignature))
          {
            _proc.AddError(_curr_name, $"'{nameText}' is not a function");
            return;
          }

          var ftype = ActualType(var_symb?.type.Get()) as FuncSignature;
          if(ftype != null)
          {
            if(!(_scope is IInstantiable))
            {
              var fp_var = new AST_CallFuncPtrVar(line, var_symb, 0, _curr_name);
              _proc.AddCallArgs(ftype, cargs, fp_var);
              ast = fp_var;
            }
            else
            {
              _proc.PeekAST().AddChild(new AST_VarRead(line, var_symb, _curr_name));
              var fp_mvar = new AST_CallFuncPtr(line, var_symb, 0, _curr_name);
              _proc.AddCallArgs(ftype, cargs, fp_mvar);
              ast = fp_mvar;
            }
            _curr_type = ftype.return_type.Get();
            if(_curr_type == null)
              _proc.AddError(_curr_name, "type '" + ftype.return_type + "' not found");
          }
          else if(func_symb != null)
          {
            bool is_method = _scope is IInstantiable && !func_symb.attribs.HasFlag(FuncAttrib.Static);

            //NOTE: a name carrying several signatures is tried one at a time and the first that
            //      takes these arguments wins. Candidates are natives, so there is no ordering
            //      subtlety to speak of; anything richer than 'it fits' waits for promotion rules
            var candidates = _proc.FindOverloads(_scope, nameText, func_symb);

            var call = _proc.PickOverload(candidates, cargs, is_method, line, _curr_name, prev_symb as VariableSymbol,
              is_method ? _scope as IType : null);
            func_symb = (FuncSymbol)call.symbol;

            ast = call;
            _curr_symb = func_symb;
            _proc.LSP_SetSymbol(_curr_name, func_symb);
            _proc.LSP_AddSemanticToken(_curr_name,
              func_symb is FuncSymbolNative ? SemanticToken.Parameter : SemanticToken.Function);
            _curr_type = func_symb.GetReturnType();
            if(call.type_args != null)
              _curr_type = Generics.Substitute(_curr_type, call.type_args);
          }
          else
          {
            _proc.AddError(_curr_name, $"'{nameText}' is not a function");
            return;
          }
        }
        else
        {
          if(var_symb != null)
          {
            bool is_write = write && arracc == null;
            var fld_symb  = var_symb as FieldSymbol;

            if(_scope is InterfaceSymbol)
            {
              _proc.AddError(_curr_name, "attributes not supported by interfaces");
              return;
            }

            if(is_write && fld_symb != null && Types.IsValueType(_curr_type) &&
               !(_proc.PeekAST().children.Count == 0 ? _paren_is_var : IsStoredVar(_proc.PeekAST())))
              _proc.AddError(_curr_name, $"'{_curr_type.GetName()}' is a value type, the change of its copy would be lost: " +
                "copy it to a variable, change that and assign it back");

            bool pass_as_ref = _proc.PeekCallByRef();
            if(!var_symb._is_ref && pass_as_ref)
              var_symb._is_ref_decl = true;

            ast = is_write
              ? (AST_Call)new AST_VarWrite(line, var_symb, _curr_name, pass_as_ref: pass_as_ref)
              : new AST_VarRead(line, var_symb, _curr_name, pass_as_ref);

            if(fld_symb != null && _scope is ClassSymbolNative)
            {
              if(ast is AST_VarRead && fld_symb.getter == null)
              {
                _proc.AddError(_curr_name, "get operation is not defined");
                return;
              }
              else if(ast is AST_VarWrite && fld_symb.setter == null)
              {
                _proc.AddError(_curr_name, "set operation is not defined");
                return;
              }
            }

            if(fld_symb != null && ast is AST_VarRead read && !pass_as_ref)
              read.type_args = Generics.GetClassTypeArgs(_scope as IType);

            _curr_type = ActualType(var_symb.type.Get());
            if(_curr_type == null)
              _proc.AddError(_curr_name, "type '" + var_symb.type + "' not found");
          }
          else if(func_symb != null)
          {
            if(func_symb is FuncSymbolScript && !(func_symb.scope is ClassSymbol) && Generics.HasTypeParams(func_symb.signature))
            {
              _proc.AddError(_curr_name, $"generic function '{nameText}' can only be called");
              return;
            }

            //NOTE: of several signatures under the name it's the one the value is expected to have
            if(_proc.PeekJsonType() is FuncSignature expected)
            {
              foreach(var cand in _proc.FindOverloads(_scope, nameText, func_symb))
              {
                if(Types.Is(cand.signature, expected))
                {
                  func_symb = cand;
                  _curr_symb = cand;
                  _proc.LSP_SetSymbol(_curr_name, cand);
                  break;
                }
              }
            }

            if(!write && _scope is IInstantiable && !func_symb.attribs.HasFlag(FuncAttrib.Static))
            {
              if(!_proc.AddMethodPtr(_curr_name, func_symb))
                return;
            }
            else
              ast = new AST_GetFuncAddr(line, func_symb, _curr_name);
            _curr_type = ActualType(func_symb.signature);
          }
          else if(name_symb is EnumSymbol enum_symb)
          {
            // Enum type name used as a qualifier (e.g. 'Color' in 'Color.Red') —
            // highlight it distinctly from a namespace, a class, or a regular variable.
            _proc.LSP_AddSemanticToken(_curr_name, SemanticToken.Enum);
            if(is_leftover)
            {
              _proc.AddError(_curr_name, $"'{nameText}' is an enum type and cannot be used as a value");
              return;
            }
            _curr_type = enum_symb;
          }
          else if(name_symb is EnumItemSymbol enum_item)
          {
            var ast_literal = new AST_Literal(ConstType.INT);
            ast_literal.nval = enum_item.val;
            _proc.PeekAST().AddChild(ast_literal);
          }
          else if(name_symb is ClassSymbol class_symb)
          {
            // Class name used as a value/qualifier (e.g. 'MyClass' in 'MyClass.StaticFoo()') —
            // highlight it distinctly from a namespace or a regular variable.
            _proc.LSP_AddSemanticToken(_curr_name, SemanticToken.Class);
            if(is_leftover)
              _proc.AddError(_curr_name, $"'{nameText}' is a class type and cannot be used as a value");
            _curr_type = class_symb;
          }
          else
          {
            _proc.AddError(_curr_name, $"'{nameText}' cannot be used in an expression");
            return;
          }
        }
      }
      else if(cargs != null)
      {
        var ftype = _curr_type as FuncSignature;
        if(ftype == null)
        {
          _proc.AddError(cargs, $"cannot call expression of type '{_curr_type?.GetName() ?? "?"}'");
          return;
        }
        var fp_res = new AST_CallFuncPtr(line, null);
        _proc.AddCallArgs(ftype, cargs, fp_res);
        ast = fp_res;
        _curr_type = ftype.return_type.Get();
        if(_curr_type == null)
          _proc.AddError(_curr_name, "type '" + ftype.return_type + "' not found");
      }

      if(ast != null)
        _proc.PeekAST().AddChild(ast);

      if(arracc != null)
        _proc.AddArrIndex(arracc, ref _curr_type, line, write);
    }
  }
}
}

#endif
