using System;
using System.Collections.Generic;

namespace bhl
{

public static class Generics
{
  //NOTE: a function gets a hidden argument for every 'T : new', it's 'func T()' creating an instance.
  //      The space makes it impossible to use the name in a script
  const string FACTORY_PREFIX = "new ";

  //NOTE: a generic function gets its type arguments as the first hidden argument, it's a TupleType
  public const string TYPES_ARG = FACTORY_PREFIX + "<>";

  //NOTE: having T in the signature isn't enough: Add(T) of []T has T of the code it's called in
  public static bool IsGeneric(FuncSymbol func)
  {
    return func.TryGetArg(0)?.name == TYPES_ARG;
  }

  public static bool HasTypeParams(IType type)
  {
    return AnyTypeParam(type, _ => true);
  }

  public static bool AnyTypeParam(IType type, Func<TypeParamType, bool> pred)
  {
    switch(type)
    {
      case TypeParamType tp:
        return pred(tp);
      case GenericArrayTypeSymbol arr:
        return AnyTypeParam(arr.item_type.Get(), pred);
      case GenericMapTypeSymbol map:
        return AnyTypeParam(map.key_type.Get(), pred) || AnyTypeParam(map.val_type.Get(), pred);
      case RefType rt:
        return AnyTypeParam(rt.subj.Get(), pred);
      case TupleType tuple:
        for(int i = 0; i < tuple.Count; ++i)
          if(AnyTypeParam(tuple[i].Get(), pred))
            return true;
        return false;
      case FuncSignature sig:
        foreach(var arg in sig.arg_types)
          if(AnyTypeParam(arg.Get(), pred))
            return true;
        return AnyTypeParam(sig.return_type.Get(), pred);
      case ClassSymbolScript cs when cs.GetTypeArgs() is {} class_args:
        foreach(var arg in class_args)
          if(AnyTypeParam(arg.Get(), pred))
            return true;
        return false;
      default:
        return false;
    }
  }

  public static bool HasUnknown(IType type, Dictionary<string, IType> type_args)
  {
    return AnyTypeParam(type, tp => !type_args.ContainsKey(tp.GetName()));
  }

  //NOTE: in the order of the declaration
  public static List<TypeParamType> GetTypeParams(FuncSignature signature)
  {
    var res = new SortedList<int, TypeParamType>();
    AnyTypeParam(signature, tp =>
    {
      res[tp.Idx] = tp;
      return false;
    });
    return new List<TypeParamType>(res.Values);
  }

  public static IType Erase(IType type)
  {
    //NOTE: the declaration itself is what the code shared by all of Stack<..> works with
    if(type is ClassSymbolScript cs && HasTypeParams(cs))
      return cs.GetGenericDecl();
    return Replace(type, _ => Types.Any, erase: true);
  }

  //NOTE: in one pass: a type argument may be a type parameter of the calling function with the same name
  public static IType Substitute(IType type, Dictionary<string, IType> type_args)
  {
    if(type_args == null)
      return type;
    return Replace(type, tp => type_args.TryGetValue(tp.GetName(), out var arg) ? arg : tp);
  }

  //of the class Stack<T> it's Stack<int>. Null if it's not a generic class
  public static Dictionary<string, IType> GetClassTypeArgs(IType type)
  {
    if(!(type is ClassSymbolScript cs && cs.GetTypeArgs() is {} args))
      return null;

    var res = new Dictionary<string, IType>();
    for(int i = 0; i < args.Count; ++i)
      res[cs.GetGenericDecl().type_params[i].GetName()] = args[i].Get();
    return res;
  }

  static IType Substitute(IType type, List<ProxyType> type_args)
  {
    return Replace(type, tp => type_args[tp.Idx].Get());
  }

  //NOTE: 'ctx' is what knows the type arguments of the code being executed: 'this' of a generic class
  //      or the hidden argument of a generic function
  internal static IType ResolveOwnType(in Val ctx, IType type)
  {
    if(ctx.obj is TupleType types)
      return ResolveOwnType(type, types.items, ref types.own_types);
    if(ctx.type is GenericClassSymbol gen)
      return type == gen.GetGenericDecl() ? gen : ResolveOwnType(type, gen.GetTypeArgs(), ref gen.own_types);
    return type;
  }

  static IType ResolveOwnType(IType type, List<ProxyType> type_args, ref Dictionary<IType, IType> cache)
  {
    cache ??= new Dictionary<IType, IType>();
    if(!cache.TryGetValue(type, out var res))
    {
      res = Substitute(type, type_args);
      (res as GenericClassSymbol)?.Setup();
      cache.Add(type, res);
    }
    return res;
  }

  static IType Replace(IType type, Func<TypeParamType, IType> fn, bool erase = false)
  {
    if(!HasTypeParams(type))
      return type;

    ProxyType Sub(ProxyType tp) => new ProxyType(Replace(tp.Get(), fn, erase));

    switch(type)
    {
      case TypeParamType tp:
        return fn(tp);
      case GenericArrayTypeSymbol arr:
      {
        var res = new GenericArrayTypeSymbol(new Origin(), Sub(arr.item_type));
        res.Setup();
        return res;
      }
      case GenericMapTypeSymbol map:
      {
        var res = new GenericMapTypeSymbol(new Origin(), Sub(map.key_type), Sub(map.val_type));
        res.Setup();
        return res;
      }
      case RefType rt:
        return new RefType(Sub(rt.subj));
      case TupleType tuple:
      {
        var res = new TupleType();
        for(int i = 0; i < tuple.Count; ++i)
          res.Add(Sub(tuple[i]));
        return res;
      }
      case FuncSignature sig:
        return new FuncSignature(sig.attribs, Sub(sig.return_type), sig.arg_types.ConvertAll(Sub));
      //NOTE: []Stack<T> is []any, otherwise it wouldn't take Stack<int>
      case ClassSymbolScript cs:
        return erase ? Types.Any : cs.GetGenericDecl().WithTypeArgs(cs.GetTypeArgs().ConvertAll(Sub));
      default:
        return type;
    }
  }

#if (BHL_PARSER || UNITY_EDITOR)
  public static bool Satisfies(IType type, TypeParamType param)
  {
    if(param.Constraint == TypeParamType.INTERFACE)
      return Types.Is(type, param.Interface);

    if(type is TypeParamType tp)
      return param.Constraint == "" || tp.Constraint == param.Constraint;

    switch(param.Constraint)
    {
      //NOTE: these are the ones the relational opcodes work for
      case TypeParamType.COMPARABLE:
        return Types.IsNumeric(type);
      case TypeParamType.NEW:
        return type is ClassSymbol && type != Types.Any && !(type is ClassSymbolNative cn && cn.creator == null);
      default:
        return true;
    }
  }

  public static string FactoryName(TypeParamType tp)
  {
    return FACTORY_PREFIX + tp.GetName();
  }

  public static bool IsHiddenArg(Symbol arg)
  {
    return arg.name.StartsWith(FACTORY_PREFIX, StringComparison.Ordinal);
  }

  //NOTE: a T argument may be widened by the ones after it, e.g. int by float or a class by its base. T inside of
  //      a type (e.g. []T) must match exactly, so it's 'settled' by the first one
  public static void Infer(IType param, IType arg, Dictionary<string, IType> type_args, HashSet<string> settled, bool exact = false)
  {
    switch(param)
    {
      case TypeParamType tp:
        var name = tp.GetName();
        if(arg == null || arg == Types.Null || arg == Types.Void || arg is TupleType || settled.Contains(name))
          break;
        if(exact)
          settled.Add(name);
        if(exact || !type_args.TryGetValue(name, out var prev) || (!Types.CanAssignTo(prev, arg) && Types.CanAssignTo(arg, prev)))
          type_args[name] = arg;
        break;
      case GenericArrayTypeSymbol arr when arg is ArrayTypeSymbol arg_arr:
        Infer(arr.item_type.Get(), arg_arr.item_type.Get(), type_args, settled, exact: true);
        break;
      case GenericMapTypeSymbol map when arg is MapTypeSymbol arg_map:
        Infer(map.key_type.Get(), arg_map.key_type.Get(), type_args, settled, exact: true);
        Infer(map.val_type.Get(), arg_map.val_type.Get(), type_args, settled, exact: true);
        break;
      case FuncSignature sig when arg is FuncSignature arg_sig:
        for(int i = 0; i < Math.Min(sig.arg_types.Count, arg_sig.arg_types.Count); ++i)
          Infer(sig.arg_types[i].Get(), arg_sig.arg_types[i].Get(), type_args, settled, exact: true);
        Infer(sig.return_type.Get(), arg_sig.return_type.Get(), type_args, settled, exact: true);
        break;
      case ClassSymbolScript cs when arg is ClassSymbolScript arg_cs && cs.GetTypeArgs() is {} args && arg_cs.GetGenericDecl() == cs.GetGenericDecl():
        for(int i = 0; i < args.Count; ++i)
          Infer(args[i].Get(), arg_cs.GetTypeArgs()[i].Get(), type_args, settled, exact: true);
        break;
      case RefType rt:
        Infer(rt.subj.Get(), arg is RefType arg_rt ? arg_rt.subj.Get() : arg, type_args, settled, exact: true);
        break;
    }
  }
#endif
}

}
