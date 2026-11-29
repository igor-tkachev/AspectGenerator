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

		[TestMethod]
		public void Virtual_MemberInfoOfVirtualCallTest()
		{
			Assert.AreEqual("AG0003=0 | Base.Save;", RunReviewProbe([MemberInfoAspect.Replace("CALLS", "b.Save();", System.StringComparison.Ordinal)]));
		}

		[TestMethod]
		public void Virtual_MemberInfoOfOverrideCallTest()
		{
			Assert.AreEqual("AG0003=0 | Derived.Load;Base.Save;", RunReviewProbe([MemberInfoAspect.Replace("CALLS", "d.Load(); b.Save();", System.StringComparison.Ordinal)]));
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
					Calls.Events += m.DeclaringType!.Name + "." + m.Name + g + "(" + p + ");";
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
			static class Calls
			{
				public static string Events = "";
				public static string Run()
				{
					Derived d = new();
					Deepest e = new();
					int i = 1;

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
		public void Virtual_MemberInfoShapesTest(string calls, string expected)
		{
			Assert.AreEqual("AG0003=0 | " + expected, RunReviewProbe([MemberInfoShapesAspect.Replace("CALLS", calls, System.StringComparison.Ordinal)]));
		}
	}
}
