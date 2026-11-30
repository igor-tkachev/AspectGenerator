using System;
using System.Collections.Generic;
using System.Collections.Immutable;

using Microsoft.CodeAnalysis.Text;

namespace AspectGenerator.FilterV2
{
	/// <summary>
	/// A bare name after <c>or</c> takes the key of the condition on its left: <c>type: *Service or *Job</c> is
	/// <c>type: *Service or type: *Job</c>. The grammar reads such a name as a compact signature, a method name; this pass
	/// over the tree of an item gives it the key, or refuses it where the key could only be meant across the precedence of
	/// <c>and</c> over <c>or</c>.
	/// <list type="bullet">
	/// <item>A bare name (a name pattern with no words, no parameter list and no return type) that is a whole operand of
	/// <c>or</c> after a single key condition takes its key, when the key's value can be a name: <c>namespace:</c>,
	/// <c>type:</c>, <c>attribute:</c>, <c>inherits:</c>, <c>implements:</c>, <c>returns:</c>, <c>param:</c> (and
	/// <c>overrides:</c> where it is a key). Its value is read as the key reads it, so <c>returns: int or string</c> reads
	/// <c>string</c> as a type. The key carries on along the chain: <c>type: A or B or C</c>.</item>
	/// <item>After <c>method:</c>, after <c>any</c>, as the first operand, and after an operand with no key condition in it
	/// at all, the name stays a method name.</item>
	/// <item>After a key whose value cannot be a name (<c>params:</c>, the properties written with words), after an operand
	/// that is no single condition but holds a key condition (<c>public and type: A or B</c>, <c>(type: A) or B</c>), and
	/// inside an operand after a key that would lend (<c>type: A or B and public</c>, <c>type: A or not B</c>,
	/// <c>type: A or (B)</c>), the name is a syntax error that says where the parentheses or the key go.</item>
	/// </list>
	/// A key never crosses parentheses, lines or items: a group is a chain of its own.
	/// </summary>
	internal static class FilterV2KeyLending
	{
		public static FilterItemSyntax Apply(FilterItemSyntax item, string text, bool overridesIsKey)
		{
			var lines   = default(ImmutableArray<FilterLineSyntax>.Builder);
			var changed = false;

			for (var i = 0; i < item.Lines.Length; i++)
			{
				var line       = item.Lines[i];
				var expression = Apply(line.Expression, text, overridesIsKey);

				if (!ReferenceEquals(expression, line.Expression))
				{
					if (!changed)
					{
						lines = ImmutableArray.CreateBuilder<FilterLineSyntax>(item.Lines.Length);
						lines.AddRange(item.Lines, i);
						changed = true;
					}

					line = new FilterLineSyntax(line.Span, line.Minus, expression);
				}

				if (changed)
					lines!.Add(line);
			}

			return changed ? new FilterItemSyntax(item.Span, item.LeadingOperator, lines!.MoveToImmutable()) : item;
		}

		/// <summary>What the operands of the <c>or</c> chains of one line decided, and the facts the decisions read.</summary>
		sealed class Pass(string text, bool overridesIsKey)
		{
			/// <summary>What a bare name is read as instead of a method name: a lent condition, or its error.</summary>
			public readonly Dictionary<FilterSyntaxNode, FilterExpressionSyntax> Replacements = [];

			/// <summary>The last key condition other than <c>method:</c> in an expression, in text order.</summary>
			public readonly Dictionary<FilterSyntaxNode, KeyConditionSyntax> LastKey = [];

			/// <summary>The names an operand after a lending key was searched for already.</summary>
			readonly HashSet<FilterSyntaxNode> _searched = [];

			public void Chain(OrExpressionSyntax or)
			{
				for (var i = 1; i < or.Operands.Length; i++)
				{
					var left    = or.Operands[i - 1];
					var operand = or.Operands[i];
					var lender  = left as KeyConditionSyntax ?? (Replacements.TryGetValue(left, out var lent) ? lent as KeyConditionSyntax : null);

					if (Bare(operand) is { } name)
					{
						if (Replacements.ContainsKey(operand))
							continue;

						if (lender is not null)
						{
							if (lender.Key == FilterKey.Method || lender.Key == FilterKey.Overrides && !overridesIsKey)
								continue;

							// `any` lends nothing: it stands alone, and the block refuses it beside another condition.
							if (!Lends(lender.Key))
								Replacements[operand] = Refuse(name, NotLendable(lender, name));
							else if (lender.Value is AnyValueSyntax)
								continue;
							else if (name.Error is { Kind: FilterSyntaxErrorKind.QuestionOutsideType } question)
								Replacements[operand] = Nullable(lender, name, question);
							else
								Replacements[operand] = Lend(lender, name);
						}
						else if (LastKey.TryGetValue(left, out var inside))
						{
							Replacements[operand] = Refuse(name, Composite(or, i, left, inside, name));
						}

						continue;
					}

					if (lender is not null && lender.Key != FilterKey.Method && lender.Value is not AnyValueSyntax && Lends(lender.Key) &&
						(lender.Key != FilterKey.Overrides || overridesIsKey))
						Search(or, i, lender, operand);
				}
			}

			/// <summary>
			/// The bare names inside an operand after a key that would lend: the operands of an <c>and</c>, the operand of
			/// <c>not</c>, the expression in parentheses, and the first operand of a chain in them (whose later operands
			/// take what their own left gives).
			/// </summary>
			void Search(OrExpressionSyntax or, int index, KeyConditionSyntax lender, FilterExpressionSyntax operand)
			{
				var stack = new Stack<FilterExpressionSyntax>();

				stack.Push(operand);

				while (stack.Count > 0)
				{
					var node = stack.Pop();

					if (!_searched.Add(node))
						continue;

					switch (node)
					{
						case AndExpressionSyntax and:
							for (var i = and.Operands.Length - 1; i >= 0; i--)
								stack.Push(and.Operands[i]);

							break;

						case NotExpressionSyntax not:
							stack.Push(not.Operand);
							break;

						case GroupExpressionSyntax group:
							stack.Push(group.Expression);
							break;

						case OrExpressionSyntax inner:
							stack.Push(inner.Operands[0]);
							break;

						case WordRunSyntax when Bare(node) is { } name && !Replacements.ContainsKey(node):
							Replacements[node] = Refuse(name, Inside(or, index, lender, operand, node, name));
							break;
					}
				}
			}

			/// <summary><c>k: B</c>, read as the key reads its value, at the place of <c>B</c>.</summary>
			FilterExpressionSyntax Lend(KeyConditionSyntax lender, NamePatternSyntax name)
			{
				var key    = Text(lender.KeySpan);
				var value  = Text(name.Span);
				var prefix = key + ": ";
				var offset = name.Span.Start - prefix.Length;
				var match  = FilterV2Parser.TryParseItem(prefix + value);

				if (match.IsSuccess && match.Value is { LeadingOperator: null, Lines: [{ Minus: null, Expression: var expression }] })
				{
					switch (expression)
					{
						case KeyConditionSyntax condition when condition.Span.Length == prefix.Length + value.Length:
							return new KeyConditionSyntax(name.Span, condition.Key, lender.KeySpan, Shift(condition.Value, offset), isLent: true);

						// What the key cannot read is reported where it stands in the name.
						case ErrorExpressionSyntax { Error: var error } when error.Span.Start >= prefix.Length:
							return new ErrorExpressionSyntax(ShiftError(error, offset)!);
					}
				}

				return Refuse(name, $"'{value}' cannot be read as a value of '{key}:'; for a method write 'method: {value}'.");
			}

			/// <summary>
			/// <c>type: A or B?</c>: a bare name is a name, and <c>?</c> after it no part of one; a nullable type takes its
			/// key.
			/// </summary>
			FilterExpressionSyntax Nullable(KeyConditionSyntax lender, NamePatternSyntax name, FilterSyntaxError question)
			{
				var value = Text(name.Span);

				return new ErrorExpressionSyntax(new FilterSyntaxError(FilterSyntaxErrorKind.QuestionOutsideType, question.Span,
					$"'?' stands only after a type, and after 'or' a bare name takes the key on its left as a name only: for the nullable type write the key, '{Text(lender.KeySpan)}: {value}'."));
			}

			string NotLendable(KeyConditionSyntax lender, NamePatternSyntax name)
			{
				var key   = Text(lender.KeySpan);
				var value = Text(name.Span);
				var takes = lender.Key == FilterKey.Params ? "takes a parameter list ('(int, ..)')" : "takes only 'any' or a reference";

				return $"'{value}' cannot be a value of '{key}:', which {takes}: after 'or', a bare name takes the key on its left only where the key takes a name. For a method write 'method: {value}'.";
			}

			/// <summary>The left operand is no single condition, but holds a key condition: <c>public and type: A or B</c>.</summary>
			string Composite(OrExpressionSyntax or, int index, FilterExpressionSyntax left, KeyConditionSyntax inside, NamePatternSyntax name)
			{
				var value   = Text(name.Span);
				var chain   = Text(TextSpan.FromBounds(or.Operands[0].Span.Start, left.Span.End));
				var keyed   = Text(inside.KeySpan) + ": " + value;
				var head    = $"After 'or', a bare name takes the key of a single condition on its left, and '{Text(left.Span)}' is not one";

				string? parentheses = null;

				if (left is GroupExpressionSyntax group && EndsKeyed(group.Expression))
				{
					parentheses = $"drop the parentheses, '{Prefix(or, index)}{Text(group.Expression.Span)} or {value}'";
				}
				else if (left is AndExpressionSyntax and && EndsKeyed(and.Operands[and.Operands.Length - 1]))
				{
					var last = and.Operands[and.Operands.Length - 1];

					parentheses = $"put the parentheses where you mean them, '{Text(TextSpan.FromBounds(or.Operands[0].Span.Start, last.Span.Start))}({Text(last.Span)} or {value})'";
				}

				return parentheses is null
					? $"{head}: write the key, '{chain} or {keyed}'; for a method write 'method: {value}'."
					: $"{head}: {parentheses}, or write the key, '{chain} or {keyed}'; for a method write 'method: {value}'.";
			}

			/// <summary>A bare name inside the operand after a key that would lend: <c>type: A or B and public</c>.</summary>
			string Inside(OrExpressionSyntax or, int index, KeyConditionSyntax lender, FilterExpressionSyntax operand, FilterSyntaxNode node, NamePatternSyntax name)
			{
				var value  = Text(name.Span);
				var before = Text(TextSpan.FromBounds(or.Operands[0].Span.Start, or.Operands[index - 1].Span.End));
				var keyed  = Text(lender.KeySpan) + ": " + value;
				var head   = "After 'or', a bare name takes the key on its left only as a whole operand";

				if (operand is AndExpressionSyntax and && ReferenceEquals(and.Operands[0], node))
				{
					var rest = Text(TextSpan.FromBounds(and.Operands[1].Span.Start, and.Span.End));

					return $"{head}: put the parentheses where you mean them, '({before} or {value}) and {rest}', or write the key, '{before} or ({keyed} and {rest})'; for a method write 'method: {value}'.";
				}

				if (operand is GroupExpressionSyntax { Expression: var only } && ReferenceEquals(only, node))
					return $"{head}: drop the parentheses, '{before} or {value}', or write the key, '{before} or ({keyed})'; for a method write 'method: {value}'.";

				var written = Text(operand.Span);
				var at      = name.Span.Start - operand.Span.Start;
				var withKey = written.Substring(0, at) + keyed + written.Substring(at + name.Span.Length);

				return $"{head}, and '{value}' stands inside '{written}': write the key, '{before} or {withKey}'; for a method write 'method: {value}'.";
			}

			/// <summary>The chain before the left operand of operand <paramref name="index"/>, with the <c>or</c> after it.</summary>
			string Prefix(OrExpressionSyntax or, int index)
			{
				return Text(TextSpan.FromBounds(or.Operands[0].Span.Start, or.Operands[index - 1].Span.Start));
			}

			/// <summary>An expression that is, or whose chain ends with, a single key condition that lends.</summary>
			bool EndsKeyed(FilterExpressionSyntax expression)
			{
				if (expression is OrExpressionSyntax or)
					expression = or.Operands[or.Operands.Length - 1];

				var condition = expression as KeyConditionSyntax ?? (Replacements.TryGetValue(expression, out var lent) ? lent as KeyConditionSyntax : null);

				return condition is not null && condition.Key != FilterKey.Method && Lends(condition.Key);
			}

			static FilterExpressionSyntax Refuse(NamePatternSyntax name, string message)
			{
				return new ErrorExpressionSyntax(new FilterSyntaxError(FilterSyntaxErrorKind.Syntax, name.Span, message));
			}

			string Text(TextSpan span)
			{
				return text.Substring(span.Start, span.Length);
			}
		}

		static FilterExpressionSyntax Apply(FilterExpressionSyntax root, string text, bool overridesIsKey)
		{
			// The facts are gathered bottom up, without recursion: a tree is as deep as the brackets of the filter.
			var pass  = new Pass(text, overridesIsKey);
			var ors   = new List<OrExpressionSyntax>();
			var stack = new Stack<(FilterExpressionSyntax Node, bool Expanded)>();

			stack.Push((root, false));

			while (stack.Count > 0)
			{
				var (node, expanded) = stack.Pop();

				if (!expanded)
				{
					stack.Push((node, true));

					foreach (var child in Operands(node))
						stack.Push((child, false));

					continue;
				}

				switch (node)
				{
					case KeyConditionSyntax { Key: not FilterKey.Method } condition:
						pass.LastKey[node] = condition;
						break;

					case OrExpressionSyntax or:
						ors.Add(or);
						break;
				}

				var operands = Operands(node);

				for (var i = operands.Count - 1; i >= 0; i--)
				{
					if (pass.LastKey.TryGetValue(operands[i], out var last))
					{
						pass.LastKey[node] = last;
						break;
					}
				}
			}

			if (ors.Count == 0)
				return root;

			foreach (var or in ors)
				pass.Chain(or);

			return pass.Replacements.Count == 0 ? root : Rebuild(root, pass.Replacements);
		}

		/// <summary>The operands of the expressions a chain can stand in; an error form is left as it was read.</summary>
		static IReadOnlyList<FilterExpressionSyntax> Operands(FilterExpressionSyntax node)
		{
			return node switch
			{
				OrExpressionSyntax    or    => or.Operands,
				AndExpressionSyntax   and   => and.Operands,
				NotExpressionSyntax   not   => new[] { not.Operand },
				GroupExpressionSyntax group => new[] { group.Expression },
				_                           => Array.Empty<FilterExpressionSyntax>(),
			};
		}

		/// <summary>The name pattern of a bare name: a compact signature with no words, no parameter list and no return type.</summary>
		static NamePatternSyntax? Bare(FilterExpressionSyntax expression)
		{
			return expression is WordRunSyntax { Words.IsEmpty: true, Signature: { Parameters: null, Returns: null } signature } ? signature.Name : null;
		}

		static bool Lends(FilterKey key)
		{
			return key is FilterKey.Namespace or FilterKey.Type or FilterKey.Attribute or FilterKey.Inherits or FilterKey.Implements
				or FilterKey.Overrides or FilterKey.Returns or FilterKey.Param;
		}

		/// <summary>The tree with the replaced nodes in their places, built bottom up without recursion.</summary>
		static FilterExpressionSyntax Rebuild(FilterExpressionSyntax root, Dictionary<FilterSyntaxNode, FilterExpressionSyntax> replacements)
		{
			var built = new Dictionary<FilterSyntaxNode, FilterExpressionSyntax>();
			var stack = new Stack<(FilterExpressionSyntax Node, bool Expanded)>();

			stack.Push((root, false));

			while (stack.Count > 0)
			{
				var (node, expanded) = stack.Pop();

				if (replacements.TryGetValue(node, out var replacement))
				{
					built[node] = replacement;
					continue;
				}

				var operands = Operands(node);

				if (!expanded)
				{
					stack.Push((node, true));

					foreach (var operand in operands)
						stack.Push((operand, false));

					continue;
				}

				var changed = false;
				var result  = new FilterExpressionSyntax[operands.Count];

				for (var i = 0; i < operands.Count; i++)
				{
					result[i] = built.TryGetValue(operands[i], out var operand) ? operand : operands[i];
					changed  |= !ReferenceEquals(result[i], operands[i]);
				}

				if (!changed)
					continue;

				built[node] = node switch
				{
					OrExpressionSyntax    or    => new OrExpressionSyntax(or.Span, ImmutableArray.Create(result)),
					AndExpressionSyntax   and   => new AndExpressionSyntax(and.Span, ImmutableArray.Create(result), and.OperatorErrors),
					NotExpressionSyntax   not   => new NotExpressionSyntax(not.Span, result[0]),
					GroupExpressionSyntax group => new GroupExpressionSyntax(group.Span, result[0]),
					_                           => throw new InvalidOperationException(node.GetType().Name),
				};
			}

			return built.TryGetValue(root, out var top) ? top : root;
		}

		// ---- spans ---------------------------------------------------------------------------------------------------

		static TextSpan Shift(TextSpan span, int offset)
		{
			return new TextSpan(span.Start + offset, span.Length);
		}

		static TextSpan? Shift(TextSpan? span, int offset)
		{
			return span is { } value ? Shift(value, offset) : null;
		}

		static FilterSyntaxError? ShiftError(FilterSyntaxError? error, int offset)
		{
			return error is null ? null : new FilterSyntaxError(error.Kind, Shift(error.Span, offset), error.Message);
		}

		static ImmutableArray<T> Shift<T>(ImmutableArray<T> nodes, int offset, Func<T, int, T> shift)
		{
			var builder = ImmutableArray.CreateBuilder<T>(nodes.Length);

			foreach (var node in nodes)
				builder.Add(shift(node, offset));

			return builder.MoveToImmutable();
		}

		/// <summary>A value read from the text <c>k: B</c>, moved to where <c>B</c> stands in the item.</summary>
		static FilterValueSyntax Shift(FilterValueSyntax value, int offset)
		{
			System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();

			return value switch
			{
				NamePatternSyntax      name      => Shift(name, offset),
				TypePatternSyntax      type      => Shift(type, offset),
				ReturnsPatternSyntax   returns   => new ReturnsPatternSyntax(Shift(returns.Span, offset), returns.RefKind, Shift(returns.Type, offset)),
				ParameterPatternSyntax parameter => Shift(parameter, offset),
				ErrorValueSyntax       error     => new ErrorValueSyntax(ShiftError(error.Error, offset)!),
				AnyValueSyntax         any       => new AnyValueSyntax(Shift(any.Span, offset)),
				ReferenceSyntax        reference => new ReferenceSyntax(Shift(reference.Span, offset), reference.Level, Shift(reference.LevelSpan, offset), reference.Target, Shift(reference.TargetSpan, offset)),
				_                                => throw new InvalidOperationException(value.GetType().Name),
			};
		}

		static NamePatternSyntax Shift(NamePatternSyntax name, int offset)
		{
			System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();

			return new NamePatternSyntax(Shift(name.Span, offset), Shift(name.Global, offset), Shift(name.Segments, offset, Shift), ShiftError(name.Error, offset));
		}

		static NameSegmentSyntax Shift(NameSegmentSyntax segment, int offset)
		{
			var arguments = segment.TypeArguments is { } list
				? new TypeArgumentsSyntax(Shift(list.Span, offset), Shift(list.Arguments, offset, Shift), ShiftError(list.Error, offset))
				: null;

			return new NameSegmentSyntax(Shift(segment.Span, offset), segment.IsGlobstar, Shift(segment.Parts, offset, Shift), arguments);
		}

		static NamePartSyntax Shift(NamePartSyntax part, int offset)
		{
			var span = Shift(part.Span, offset);

			return part.Kind switch
			{
				NamePartKind.Text when part.IsQuoted => NamePartSyntax.Quoted(span, part.Text!, ShiftError(part.Error, offset)),
				NamePartKind.Text                    => NamePartSyntax.Name(span, part.Text!),
				NamePartKind.Star                    => NamePartSyntax.Star(span),
				NamePartKind.Alternatives            => NamePartSyntax.Choice(span, Shift(part.Alternatives, offset, Shift)),
				_                                    => NamePartSyntax.Refused(ShiftError(part.Error, offset)!),
			};
		}

		static TypePatternSyntax Shift(TypePatternSyntax type, int offset)
		{
			System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();

			TypeCoreSyntax core = type.Core switch
			{
				NamedTypeSyntax           named        => new NamedTypeSyntax(Shift(named.Name, offset)),
				TupleTypeSyntax           tuple        => new TupleTypeSyntax(Shift(tuple.Span, offset), Shift(tuple.Elements, offset, Shift)),
				TypeAlternativesSyntax    alternatives => new TypeAlternativesSyntax(Shift(alternatives.Span, offset), Shift(alternatives.Alternatives, offset, Shift)),
				FunctionPointerTypeSyntax pointer      => new FunctionPointerTypeSyntax(Shift(pointer.Span, offset), pointer.CallingConvention, pointer.UnmanagedConventions,
					Shift(pointer.Parameters, offset, static (p, o) => new FunctionPointerParameterSyntax(Shift(p.Span, o), p.Modifier, Shift(p.Type, o)))),
				_                                      => throw new InvalidOperationException(type.Core.GetType().Name),
			};

			return new TypePatternSyntax(Shift(type.Span, offset), core, Shift(type.Suffixes, offset, static (s, o) => new TypeSuffixSyntax(Shift(s.Span, o), s.Rank)));
		}

		static ParameterPatternSyntax Shift(ParameterPatternSyntax parameter, int offset)
		{
			return new ParameterPatternSyntax(Shift(parameter.Span, offset), parameter.Kind, parameter.Modifiers,
				parameter.Type is { } type ? Shift(type, offset) : null, ShiftError(parameter.Error, offset));
		}
	}
}
