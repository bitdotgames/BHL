# Object-Oriented Programming in BHL

> Examples below use `std.io.WriteLine`, which needs `import ":std:io"` at the top of the file.

## Classes

### Class Definition

Classes in BHL are defined using the `class` keyword. When accessing class members or methods within a class, you must use the `this` keyword:

```bhl
class Person {
    string name
    int age
    
    func void SayHello() {
        std.io.WriteLine("Hello, " + this.name)
    }
    
    func void SetDetails(string name, int age) {
        this.name = name  // Must use this to access fields
        this.age = age
    }
    
    func string GetGreeting() {
        return this.FormatGreeting()  // Must use this for method calls too
    }
    
    func string FormatGreeting() {
        return "Hello, " + this.name + ", age " + (string)this.age
    }
}
```

Important rules about `this`:
1. Required when accessing any instance field within the class
2. Required when calling any instance method within the class
3. Not required when accessing parameters or local variables
4. Not required when accessing static members

### Creating Objects

Objects can be created and initialized in two ways:

1. Using separate assignments:
```bhl
var person = new Person
person.name = "John"
person.age = 30
```

2. Using JSON-like initialization syntax:
```bhl
// Basic object initialization
Person person = {
    name: "John",
    age: 30
}

// Nested objects
Employee employee = {
    name: "John",
    age: 30,
    department: "Engineering",
    address: {
        street: "123 Main St",
        city: "San Francisco"
    }
}

// Arrays in initialization
Team team = {
    name: "Engineering",
    members: [
        {name: "John", age: 30},
        {name: "Alice", age: 25}
    ],
    skills: ["C#", "BHL", "Git"]
}

// Maps are created empty and filled by assignment - there is no map literal
Company company = {
    name: "TechCorp"
}
company.departments["eng"] = {name: "Engineering", size: 50}
company.departments["hr"]  = {name: "HR", size: 10}
```

A JSON-like initializer takes identifier keys (`name:`), so it builds objects and
arrays. Maps are filled afterwards, as above.

```bhl
class Employee : Person {
    string department
    
    func void Work() {
        // Method implementation
    }
}
```

Single inheritance only; no self-inheritance. Use `base` to access parent members.

### Constructors

A constructor is a method named like its class and declared without a return type. It runs
when an object is created, and a class may have several of them as long as their arguments
differ:

```bhl
class Unit {
    string name
    int hp

    func Unit(string name, int hp = 100) {
        this.name = name
        this.hp = hp
    }

    func Unit(UnitConf conf) {
        this.name = conf.name
        this.hp = conf.hp
    }
}

var a = new Unit("orc")
var b = new Unit(hp: 7, name: "rat")
var c = new Unit(conf) {name: "boss"}   // the constructor runs first, then {..} is applied
```

Rules:
1. `new Unit`, `new Unit()` and `{..}` call the constructor that needs no arguments. If the
   class has constructors but none of them fits, that is a compile error
2. A constructor can't be `coro`, `static`, `virtual` or `override`, and can't return a value
   (a bare `return` is fine)
3. A class that declares no constructors is created by the constructors of its base class
4. A constructor of a derived class first runs the base constructor that needs no arguments.
   To run another one, call it with `base(..)` as the first statement:

```bhl
class Boss : Unit {
    func Boss(string name) {
        base(name, 1000)
    }
}
```

A method can't be named like its class: declared with a return type it is a compile error.

A class bound from C# can have constructors too, see [C# bindings](csharp-bindings.md#constructors-with-arguments).

### Method Pointers

A method taken as a value, without calling it, gives a function pointer bound to its object.
Its type is the method's signature:

```bhl
class Unit {
    int hp

    func void Hit(int dmg) {
        this.hp = this.hp - dmg
    }
}

Unit u = {hp: 100}
func void(int) hit = u.Hit   // captures the object u refers to
hit(10)                      // same as u.Hit(10)
```

It can be stored, returned and passed like any other function pointer:

```bhl
button.on_click = this.OnClick
timer.Every(1.0, unit.Regen)
```

Rules:
1. The object is captured when the pointer is taken and is kept alive by it. An object that
   stores a pointer to its own method keeps itself alive, the same as with a lambda using `this`
2. Virtual and interface methods are dispatched on the captured object, so its override runs
3. A method with several signatures gives the one matching the type it is assigned or passed to
4. All arguments are passed explicitly, default values and `...` do not apply through a pointer
5. Not supported: methods with `ref` arguments, `base.Method` as a value, and taking a pointer
   outside a function (in a global variable's initializer)

### Base Class Access

In derived classes, you can use the `base` keyword to access members of the base class:

```bhl
class Base {
    int a
    func int getA() {
        return this.a
    }
}

class Derived : Base {
    int new_a
    
    func int getTotal() {
        // Access base class field
        return base.a + this.new_a
    }
    
    // Override base method
    override func int getA() {
        // Call base class method
        return base.getA() + this.new_a
    }
}
```

Important notes about `base`:
1. The `base` keyword can only be used in classes that inherit from another class
2. It provides access to both fields and methods of the base class
3. Commonly used in overridden methods to call the base class implementation
4. Cannot be used in a root class (class without inheritance)

### Virtual and Override Methods

BHL supports method overriding through the `virtual` and `override` keywords:

```bhl
class Base {
    virtual func int calculate() {
        return 42
    }
}

class Derived : Base {
    // Must use 'override' to override a virtual method
    override func int calculate() {
        return 100
    }
}
```

Important rules for virtual methods:
1. Only methods marked as `virtual` can be overridden
2. Overriding methods must use the `override` keyword
3. Method signatures must match exactly (including return type and parameters)
4. Virtual methods cannot have default arguments
5. Both regular and coroutine methods can be virtual

Example with base class call:
```bhl
class Foo {
    int a
    
    virtual func int getA() {
        return this.a
    }
}

class Bar : Foo {
    int new_a
    
    override func int getA() {
        // Can call base class implementation
        return base.getA() + this.new_a
    }
}
```

Virtual coroutines example:
```bhl
class Base {
    coro virtual func int process() {
        yield()
        return 42
    }
}

class Derived : Base {
    coro override func int process() {
        yield()
        return 100
    }
}
```

## Class Members

### Fields
- Instance fields
- Static fields
- Access modifiers (if applicable)

### Methods
```bhl
class Calculator {
    // Instance method
    func int Add(int a, int b) {
        return a + b
    }
    
    // Static method
    static func int Multiply(int a, int b) {
        return a * b
    }
}
```

### Properties
Fields can be accessed directly in BHL:
```bhl
class User {
    string name
    int age
}

func test() {
    var user = new User
    user.name = "Alice"  // Direct field access
    user.age = 25
}
```

## Interfaces

### Interface Definition
```bhl
interface IMovable {
    func void Move(float x, float y)
    func float GetSpeed()
}
```

### Implementing Interfaces
```bhl
class Car : IMovable {
    func void Move(float x, float y) {
        // Implementation
    }
    
    func float GetSpeed() {
        // Implementation
        return 0.0
    }
}
```
