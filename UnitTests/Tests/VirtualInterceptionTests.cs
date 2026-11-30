using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AspectGenerator.Tests
{
	/// <summary>
	/// Pins which calls get an aspect applied on a virtual, overriding, abstract or interface member. A call is intercepted
	/// when it binds to the member that carries the aspect; the body that runs is always the run-time override.
	/// </summary>
	public partial class CompilerTests
	{
		const string VirtualAspect =
			"""
			using System;
			using AspectGenerator;
			[Aspect(OnBeforeCall = nameof(Before))]
			[AttributeUsage(AttributeTargets.Method)]
			sealed class LogAttribute : Attribute
			{
				public static void Before(InterceptInfo info) { Calls.Events += "log;"; }
			}
			static partial class Calls
			{
				public static string Events = "";
			}
			""";

		const string VirtualHierarchy =
			"""
			class Base
			{
				[Log] public virtual void Save() { Calls.Events += "Base.Save;"; }
				public virtual void Load() { Calls.Events += "Base.Load;"; }
				public virtual void Mark() { Calls.Events += "Base.Mark;"; }
			}
			class Derived : Base
			{
				public override void Save() { Calls.Events += "Derived.Save;"; }
				[Log] public override void Load() { Calls.Events += "Derived.Load;"; }
				public override void Mark() { Calls.Events += "Derived.Mark;"; }
			}
			abstract class Shape
			{
				[Log] public abstract void Draw();
			}
			class Circle : Shape
			{
				public override void Draw() { Calls.Events += "Circle.Draw;"; }
			}
			interface IRun
			{
				void Run();
			}
			class Runner
			{
				[Log] public void Run() { Calls.Events += "Runner.Run;"; }
			}
			class DerivedRunner : Runner, IRun
			{
			}
			interface IGo
			{
				[Log] void Go();
			}
			class Goer : IGo
			{
				public void Go() { Calls.Events += "Goer.Go;"; }
			}
			static partial class Calls
			{
				public static string Run()
				{
					Derived d = new();
					Base b = d;
					Circle c = new();
					Shape s = c;
					DerivedRunner dr = new();
					IRun r = dr;
					Goer g = new();
					IGo ig = g;

					CALLS

					return Events;
				}
			}
			""";

		[TestMethod]
		[DataRow("b.Save();",  "log;Derived.Save;", DisplayName = "Aspect on virtual: base-typed call is intercepted")]
		[DataRow("d.Save();",  "Derived.Save;",     DisplayName = "Aspect on virtual: derived-typed call binds to the override, not intercepted")]
		[DataRow("d.Load();",  "log;Derived.Load;", DisplayName = "Aspect on override: derived-typed call is intercepted")]
		[DataRow("b.Load();",  "Derived.Load;",     DisplayName = "Aspect on override: base-typed call binds to the virtual, not intercepted")]
		[DataRow("s.Draw();",  "log;Circle.Draw;",  DisplayName = "Aspect on abstract: abstract-typed call is intercepted, override body runs")]
		[DataRow("c.Draw();",  "Circle.Draw;",      DisplayName = "Aspect on abstract: derived-typed call binds to the override, not intercepted")]
		[DataRow("r.Run();",   "Runner.Run;",       DisplayName = "Aspect on implementation: interface-typed call not intercepted")]
		[DataRow("dr.Run();",  "log;Runner.Run;",   DisplayName = "Aspect on implementation: class-typed call is intercepted")]
		[DataRow("ig.Go();",   "log;Goer.Go;",      DisplayName = "Aspect on interface member: interface-typed call is intercepted, implementation runs")]
		[DataRow("g.Go();",    "Goer.Go;",          DisplayName = "Aspect on interface member: class-typed call binds to the implementation, not intercepted")]
		[DataRow("b.Mark(); d.Mark();", "Derived.Mark;Derived.Mark;", DisplayName = "No aspect: nothing is intercepted")]
		public void Virtual_InterceptedCallsTest(string calls, string expected)
		{
			Assert.AreEqual("AG0003=0 | " + expected, RunReviewProbe([VirtualAspect, VirtualHierarchy.Replace("CALLS", calls, System.StringComparison.Ordinal)]));
		}

		/// <summary>
		/// A provider hierarchy: an interface, a base class that implements it with a virtual method, and a provider that
		/// overrides it. ASSEMBLY, BASE and OVERRIDE are where the aspect is applied; CALLS the calls.
		/// </summary>
		const string ProviderHierarchy =
			"""
			using System;
			using AspectGenerator;
			ASSEMBLY
			[Aspect(OnBeforeCall = nameof(Before))]
			[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Method)]
			sealed class LogAttribute : Attribute
			{
				public string? TargetFilter { get; set; }
				public static void Before(InterceptInfo info) { Calls.Events += "log;"; }
			}
			interface IProvider
			{
				void Init();
			}
			class ProviderBase : IProvider
			{
				BASE public virtual void Init() { Calls.Events += "ProviderBase.Init;"; }
			}
			class OracleProvider : ProviderBase
			{
				OVERRIDE public override void Init() { Calls.Events += "OracleProvider.Init;"; }
			}
			static class Calls
			{
				public static string Events = "";
				public static string Run()
				{
					OracleProvider oracle = new();
					ProviderBase provider = oracle;
					IProvider contract = oracle;

					CALLS

					return Events;
				}
			}
			""";

		static string RunProvider(string assembly, string onBase, string onOverride, string calls)
		{
			var source = ProviderHierarchy
				.Replace("ASSEMBLY", assembly, System.StringComparison.Ordinal)
				.Replace("BASE", onBase, System.StringComparison.Ordinal)
				.Replace("OVERRIDE", onOverride, System.StringComparison.Ordinal)
				.Replace("CALLS", calls, System.StringComparison.Ordinal);

			return RunReviewProbe([source]);
		}

		[TestMethod]
		[DataRow("provider.Init();", "log;OracleProvider.Init;", DisplayName = "Aspect on the virtual base method: a call through the base type is intercepted, the override runs")]
		[DataRow("oracle.Init();",   "OracleProvider.Init;",     DisplayName = "Aspect on the virtual base method: a call through the derived type binds to the override, not intercepted")]
		[DataRow("contract.Init();", "OracleProvider.Init;",     DisplayName = "Aspect on the virtual base method: a call through the interface binds to the interface member, not intercepted")]
		public void Virtual_AspectOnTheBaseMethodTest(string calls, string expected)
		{
			Assert.AreEqual("AG0003=0 | " + expected, RunProvider("", "[Log]", "", calls));
		}

		[TestMethod]
		[DataRow("oracle.Init();",   "log;OracleProvider.Init;", DisplayName = "Aspect on the override: a call through the derived type is intercepted")]
		[DataRow("provider.Init();", "OracleProvider.Init;",     DisplayName = "Aspect on the override: a call through the base type binds to the virtual method, not intercepted")]
		[DataRow("contract.Init();", "OracleProvider.Init;",     DisplayName = "Aspect on the override: a call through the interface binds to the interface member, not intercepted")]
		public void Virtual_AspectOnTheOverrideTest(string calls, string expected)
		{
			Assert.AreEqual("AG0003=0 | " + expected, RunProvider("", "", "[Log]", calls));
		}

		const string AllThreeCalls = "provider.Init(); Calls.Events += \"|\"; oracle.Init(); Calls.Events += \"|\"; contract.Init();";

		[TestMethod]
		public void Virtual_InheritsWithTheInterfaceMemberCatchesEveryCallTest()
		{
			// The interface member, the base method that implements it and the override that implements it through the base.
			Assert.AreEqual(
				"AG0003=0 | log;OracleProvider.Init;|log;OracleProvider.Init;|log;OracleProvider.Init;",
				RunProvider("[assembly: Log(TargetFilter = \"inherits: IProvider.Init\")]", "", "", AllThreeCalls));
		}

		[TestMethod]
		public void Virtual_InheritsWithTheBaseMethodCatchesTheBaseAndItsOverridesTest()
		{
			// The base method and its overrides; a call through the interface binds to the interface member, which is none of them.
			Assert.AreEqual(
				"AG0003=0 | log;OracleProvider.Init;|log;OracleProvider.Init;|OracleProvider.Init;",
				RunProvider("[assembly: Log(TargetFilter = \"inherits: ProviderBase.Init\")]", "", "", AllThreeCalls));

			// With the word, the overrides alone: the call bound to the base method is left alone.
			Assert.AreEqual(
				"AG0003=0 | OracleProvider.Init;|log;OracleProvider.Init;|OracleProvider.Init;",
				RunProvider("[assembly: Log(TargetFilter = \"inherits: ProviderBase.Init and override\")]", "", "", AllThreeCalls));
		}

		const string MemberInfoAspect =
			"""
			using System;
			using AspectGenerator;
			[Aspect(OnBeforeCall = nameof(Before))]
			[AttributeUsage(AttributeTargets.Method)]
			sealed class WhoAttribute : Attribute
			{
				public static void Before(InterceptInfo info) { Calls.Events += info.MemberInfo.DeclaringType!.Name + "." + info.MemberInfo.Name + ";"; }
			}
			class Base
			{
				public virtual void Load() { }
				[Who] public virtual void Save() { }
			}
			class Derived : Base
			{
				[Who] public override void Load() { }
			}
			static class Calls
			{
				public static string Events = "";
				public static string Run()
				{
					Derived d = new();
					Base b = d;

					CALLS

					return Events;
				}
			}
			""";

		/// <summary>
		/// The symbols of a consumer that targets .NET 5 or later. The generated code reads them, so a MemberInfo case runs
		/// once compiled as such a consumer and once as one that targets .NET Framework or .NET Standard.
		/// </summary>
		static readonly string[] ModernNetSymbols = ["NET", "NET5_0_OR_GREATER", "NET6_0_OR_GREATER", "NET7_0_OR_GREATER", "NET8_0_OR_GREATER", "NET9_0_OR_GREATER", "NET10_0_OR_GREATER"];

		static void AssertMemberInfo(string expected, string source)
		{
			Assert.AreEqual(expected, RunReviewProbe([source]),                   "Compiled without .NET symbols");
			Assert.AreEqual(expected, RunReviewProbe([source], ModernNetSymbols), "Compiled with the symbols of .NET 10");
		}

		[TestMethod]
		public void Virtual_MemberInfoOfVirtualCallTest()
		{
			AssertMemberInfo("AG0003=0 | Base.Save;", MemberInfoAspect.Replace("CALLS", "b.Save();", System.StringComparison.Ordinal));
		}

		[TestMethod]
		public void Virtual_MemberInfoOfOverrideCallTest()
		{
			AssertMemberInfo("AG0003=0 | Derived.Load;Base.Save;", MemberInfoAspect.Replace("CALLS", "d.Load(); b.Save();", System.StringComparison.Ordinal));
		}

		const string MemberInfoShapesAspect =
			"""
			using System;
			using System.Linq;
			using AspectGenerator;
			[Aspect(OnBeforeCall = nameof(Before))]
			[AttributeUsage(AttributeTargets.Method)]
			sealed class WhoAttribute : Attribute
			{
				public static void Before(InterceptInfo info)
				{
					var m = info.MemberInfo;
					var p = string.Join(",", ((System.Reflection.MethodInfo)m).GetParameters().Select(x => x.ParameterType.Name));
					var g = ((System.Reflection.MethodInfo)m).IsGenericMethod ? "<" + string.Join(",", ((System.Reflection.MethodInfo)m).GetGenericArguments().Select(x => x.Name)) + ">" : "";
					Calls.Events += m.DeclaringType!.Name + "." + m.Name + g + "(" + p + ")" + (((System.Reflection.MethodInfo)m).ContainsGenericParameters ? "!open" : "") + ";";
				}
			}
			class Base
			{
				public virtual T Convert<T>(T value, int n) { return value; }
				public virtual void Put(int value) { }
				public virtual void Put(string value) { }
				public virtual void Fill(ref int value, out string text) { text = ""; }
			}
			class Derived : Base
			{
				[Who] public override T Convert<T>(T value, int n) { return value; }
				[Who] public override void Put(int value) { }
				[Who] public override void Put(string value) { }
				[Who] public override void Fill(ref int value, out string text) { text = ""; }
			}
			class Deepest : Derived
			{
			}
			class Arity
			{
				public virtual void M(int v) { }
				public virtual void M<T>(int v) { }
			}
			class ArityDer : Arity
			{
				[Who] public override void M(int v) { }
				[Who] public override void M<T>(int v) { }
			}
			class GBase<T>
			{
				public virtual T Get(T value) { return value; }
				public virtual U Conv<U>(T value, U other) { return other; }
			}
			class GDer<T> : GBase<T>
			{
				[Who] public override T Get(T value) { return value; }
				[Who] public override U Conv<U>(T value, U other) { return other; }
			}
			class StrDer : GBase<string>
			{
				[Who] public override string Get(string value) { return value; }
			}
			struct Pt
			{
				[Who] public override string ToString() { return ""; }
			}
			class IdBase
			{
				public virtual T Id<T>(T value) { return value; }
			}
			class IdDer : IdBase
			{
				[Who] public override T Id<T>(T value) { return value; }
			}
			class NullableBase
			{
				public virtual void M<T>(T? value) where T : struct { }
			}
			class NullableDer : NullableBase
			{
				[Who] public override void M<T>(T? value) { }
			}
			class TupleBase
			{
				public virtual void M<T>((T, int) value) { }
				public virtual void N<T>((T a, int b) value) { }
			}
			class TupleDer : TupleBase
			{
				[Who] public override void M<T>((T, int) value) { }
				[Who] public override void N<T>((T a, int b) value) { }
			}
			class ArityGBase<T>
			{
				public virtual void M(T value) { }
				public virtual void M<U>(T value) { }
			}
			class ArityGDer<T> : ArityGBase<T>
			{
				[Who] public override void M(T value) { }
				[Who] public override void M<U>(T value) { }
			}
			static class Gen
			{
				public static void Via<U>(GDer<U> g, U value) { g.Get(value); }
				public static void Id<Q>(IdDer d, Q value) { d.Id(value); }
				public static void Conv<A, B>(GDer<A> g, A a, B b) { g.Conv(a, b); }
				public static void Arity<A, B>(ArityGDer<A> g, A a) { g.M(a); g.M<B>(a); g.M<System.Collections.Generic.List<B>>(a); }
			}
			static class Calls
			{
				public static string Events = "";
				public static string Run()
				{
					Derived d = new();
					Deepest e = new();
					int i = 1;
					ArityDer a = new();
					GDer<int> gi = new();
					StrDer sd = new();
					Pt pt = default;

					CALLS

					return Events;
				}
			}
			""";

		[TestMethod]
		[DataRow("d.Convert<string>(\"a\", 1);", "Derived.Convert<String>(String,Int32);", DisplayName = "MemberInfo of a generic override")]
		[DataRow("d.Put(1); d.Put(\"a\");",      "Derived.Put(Int32);Derived.Put(String);", DisplayName = "MemberInfo of an overload pair")]
		[DataRow("d.Fill(ref i, out _);",       "Derived.Fill(Int32&,String&);",           DisplayName = "MemberInfo of an override with ref and out parameters")]
		[DataRow("e.Put(1);",                   "Derived.Put(Int32);",                     DisplayName = "MemberInfo of an override called through a derived receiver")]
		[DataRow("a.M(1); a.M<string>(1);",     "ArityDer.M(Int32);ArityDer.M<String>(Int32);", DisplayName = "MemberInfo of overloads that differ by generic arity")]
		[DataRow("gi.Get(1);",                  "GDer`1.Get(Int32);",                       DisplayName = "MemberInfo of an override in a generic class")]
		[DataRow("gi.Conv<string>(1, \"a\");",  "GDer`1.Conv<String>(Int32,String);",       DisplayName = "MemberInfo of a generic override in a generic class")]
		[DataRow("sd.Get(\"a\");",              "StrDer.Get(String);",                      DisplayName = "MemberInfo of an override of a closed generic base")]
		[DataRow("Gen.Via(gi, 1); Gen.Via(new GDer<string>(), \"a\");", "GDer`1.Get(Int32);GDer`1.Get(String);", DisplayName = "MemberInfo of an override of a generic class through a generic interceptor")]
		[DataRow("pt.ToString();",              "Pt.ToString();",                           DisplayName = "MemberInfo of a struct ToString override")]
		[DataRow("Gen.Id(new IdDer(), 1);",     "IdDer.Id<Int32>(Int32);",                  DisplayName = "MemberInfo of a generic override called from a generic method")]
		[DataRow("Gen.Conv(gi, 1, \"a\");",     "GDer`1.Conv<String>(Int32,String);",       DisplayName = "MemberInfo of a generic override in a generic class called from a generic method")]
		[DataRow("Gen.Arity<int, string>(new ArityGDer<int>(), 1);", "ArityGDer`1.M(Int32);ArityGDer`1.M<String>(Int32);ArityGDer`1.M<List`1>(Int32);", DisplayName = "MemberInfo of generic-arity overloads in a generic class called from a generic method")]
		[DataRow("new NullableDer().M<int>(1);", "NullableDer.M<Int32>(Nullable`1);",       DisplayName = "MemberInfo of a generic override with a Nullable of its type parameter")]
		[DataRow("new TupleDer().M((\"\", 1));", "TupleDer.M<String>(ValueTuple`2);",       DisplayName = "MemberInfo of a generic override with an unnamed tuple of its type parameter")]
		[DataRow("new TupleDer().N((\"\", 1));", "TupleDer.N<String>(ValueTuple`2);",       DisplayName = "MemberInfo of a generic override with a named tuple of its type parameter")]
		public void Virtual_MemberInfoShapesTest(string calls, string expected)
		{
			AssertMemberInfo("AG0003=0 | " + expected, MemberInfoShapesAspect.Replace("CALLS", calls, System.StringComparison.Ordinal));
		}
	}
}
