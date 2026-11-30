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
	/// <c>and</c> over <c>or</c> or across parentheses.
	/// <para>
	/// For every operand of an <c>or</c> chain but the first, the leftmost leaf of the operand (the operand itself, or the
	/// first operand of its <c>and</c> chain, through <c>not</c> and parentheses) decides, where it is a bare name: a name
	/// pattern with no words, no parameter list and no return type.
	/// </para>
	/// <list type="bullet">
	/// <item>Where the operand on its left holds no key condition other than <c>method:</c>, it is a method name.</item>
	/// <item>Where it is the whole operand, and the operand on its left is a single key condition (or a bare name that took
	/// a key) whose key takes a name, it takes the key: <c>namespace:</c>, <c>type:</c>, <c>attribute:</c>,
	/// <c>inherits:</c>, <c>implements:</c>, <c>returns:</c>, <c>param:</c> (and <c>overrides:</c> where it is a key). Its
	/// value is read as the key reads it, so <c>returns: int or string</c> reads <c>string</c> as a type, and the key
	/// carries on along the chain: <c>type: A or B or C</c>.</item>
	/// <item>Anywhere else it is a syntax error that says where the parentheses or the key go: after a key whose value
	/// cannot be a name (<c>params: (int) or B</c>), after an operand that holds a key condition but is no single
	/// condition (<c>public and type: A or B</c>), and heading an operand that is more than the name
	/// (<c>type: A or B and public</c>, <c>type: A or not B</c>, <c>(type: A) or B and public</c>).</item>
	/// </list>
	/// A bare name that does not head its operand (<c>type: A or public and B</c>) is a method name, as after any
	/// <c>and</c>. A key never crosses parentheses, lines or items: a group is a chain of its own.
	/// </summary>
	internal static class FilterV2KeyLending
	{
		public static FilterItemSyntax Apply(FilterItemSyntax item, string text, bool overridesIsKey, bool hints = true)
		{
			var lines   = default(ImmutableArray<FilterLineSyntax>.Builder);
			var changed = false;

			for (var i = 0; i < item.Lines.Length; i++)
			{
				var line       = item.Lines[i];
				var expression = hints && line.Expression is ErrorExpressionSyntax bad
					? Hint(line, bad, text, overridesIsKey)
					: Apply(line.Expression, text, overridesIsKey);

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

		/// <summary>
		/// A line the grammar could not read, where what follows the last <c>or</c> before the error reads as a value of the
		/// key on its left but is no bare name (<c>returns: int or int[]</c>, <c>param: int or ref int</c>): the error
		/// says that the key is lent to a name only, and how to write the value.
		/// </summary>
		static FilterExpressionSyntax Hint(FilterLineSyntax line, ErrorExpressionSyntax bad, string text, bool overridesIsKey)
		{
			if (bad.Error.Kind != FilterSyntaxErrorKind.Syntax || !bad.ErrorParts.IsEmpty)
				return bad;

			var failure = bad.Error.Span.Start;
			var or      = -1;
			var depth   = 0;

			for (var i = line.Span.Start; i < failure; i++)
			{
				var ch = text[i];

				if (ch == '"')
				{
					for (i++; i < failure && text[i] != '"'; i++)
						if (text[i] == '\\')
							i++;
				}
				else if (ch is '(' or '[' or '{' or '<')
				{
					depth++;
				}
				else if (ch is ')' or ']' or '}' or '>')
				{
					depth--;
				}
				else if (depth == 0 && ch == 'o' && i + 2 < text.Length && text[i + 1] == 'r' && char.IsWhiteSpace(text[i + 2]) && i > line.Span.Start && char.IsWhiteSpace(text[i - 1]))
				{
					or = i;
				}
			}

			if (or < 0)
				return bad;

			var left = text.Substring(line.Span.Start, or - line.Span.Start).TrimStart();
			var rest = text.Substring(or + 2, bad.Error.Span.End - or - 2).Trim();

			if (left.StartsWith("-", StringComparison.Ordinal))
				left = left.Substring(1);

			var reading = FilterV2Reader.Read(left, overridesIsKey, hints: false);

			if (reading.HasErrors || reading.Item is not { Lines: [{ Expression: var expression }] })
				return bad;

			if (expression is OrExpressionSyntax chain)
				expression = chain.Operands[chain.Operands.Length - 1];

			if (expression is not KeyConditionSyntax { Key: var key } lender || key == FilterKey.Method || !Lends(key) || (key == FilterKey.Overrides && !overridesIsKey))
				return bad;

			var keyed = left.Substring(lender.KeySpan.Start, lender.KeySpan.Length) + ": " + rest;
			var value = FilterV2Reader.Read(keyed, overridesIsKey, hints: false);

			if (value.HasErrors || value.Item is not { Lines: [{ Minus: null, Expression: KeyConditionSyntax }] })
				return bad;

			return new ErrorExpressionSyntax(new FilterSyntaxError(bad.Error.Kind, bad.Error.Span,
				$"{bad.Error.Message} After 'or', a bare name takes the key on its left only as a name: for this value write the key, '{Clip(keyed)}'."));
		}

		/// <summary>What the operands of the <c>or</c> chains of one line decided, and the facts the decisions read.</summary>
		sealed class Pass(string text, bool overridesIsKey)
		{
			/// <summary>What a bare name is read as instead of a method name: a lent condition, or its error.</summary>
			public readonly Dictionary<FilterSyntaxNode, FilterExpressionSyntax> Replacements = [];

			/// <summary>The last key condition other than <c>method:</c> in an expression, in text order.</summary>
			public readonly Dictionary<FilterSyntaxNode, KeyConditionSyntax> LastKey = [];

			/// <summary>
			/// For each operand but the first: the leftmost leaf of the operand, if it is a bare name, decides. After an
			/// operand with no key condition but <c>method:</c> in it, it is a method name; as the whole operand after a
			/// single condition with a key that takes a name, it takes the key; anywhere else it is refused.
			/// </summary>
			public void Chain(OrExpressionSyntax or)
			{
				for (var i = 1; i < or.Operands.Length; i++)
				{
					var left    = or.Operands[i - 1];
					var operand = or.Operands[i];
					var leaf    = Leftmost(operand);

					if (Bare(leaf) is not { } name || Replacements.ContainsKey(leaf))
						continue;

					var lender = Keyed(left);
					var inside = lender is { Key: not FilterKey.Method } ? lender : LastKey.TryGetValue(left, out var last) ? last : null;

					// A key that is no key here is reported as such, and lends nothing.
					if (inside is null || (inside.Key == FilterKey.Overrides && !overridesIsKey))
						continue;

					if (ReferenceEquals(leaf, operand) && ReferenceEquals(lender, inside))
					{
						if (!Lends(inside.Key))
							Replacements[leaf] = Refuse(name, NotLendable(inside, name));
						else if (name.Error is { Kind: FilterSyntaxErrorKind.QuestionOutsideType } question)
							Replacements[leaf] = Nullable(inside, name, question);
						else
							Replacements[leaf] = Lend(inside, name);
					}
					else if (ReferenceEquals(leaf, operand))
					{
						Replacements[leaf] = Refuse(name, Composite(or, i, inside, name));
					}
					else
					{
						Replacements[leaf] = Refuse(name, Inside(or, i, inside, name));
					}
				}
			}

			/// <summary>The condition an operand is, where it is a single key condition: as written, or a bare name that took a key.</summary>
			KeyConditionSyntax? Keyed(FilterExpressionSyntax operand)
			{
				return operand as KeyConditionSyntax ?? (Replacements.TryGetValue(operand, out var lent) ? lent as KeyConditionSyntax : null);
			}

			/// <summary>The leftmost leaf of an operand: through the first operand of a chain, <c>not</c> and parentheses.</summary>
			static FilterExpressionSyntax Leftmost(FilterExpressionSyntax operand)
			{
				while (true)
				{
					switch (operand)
					{
						case AndExpressionSyntax   and:   operand = and.Operands[0]; break;
						case OrExpressionSyntax    or:    operand = or.Operands[0];  break;
						case NotExpressionSyntax   not:   operand = not.Operand;     break;
						case GroupExpressionSyntax group: operand = group.Expression; break;
						default:                          return operand;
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
				var value = Clip(Text(name.Span));
				var takes = lender.Key == FilterKey.Params ? "takes a parameter list ('(int, ..)')" : "takes only 'any' or a reference";

				return $"'{value}' cannot be a value of '{key}:', which {takes}: after 'or', a bare name takes the key on its left only where the key takes a name. For a method write 'method: {value}'.";
			}

			/// <summary>The left operand is no single condition, but holds a key condition: <c>public and type: A or B</c>.</summary>
			string Composite(OrExpressionSyntax or, int index, KeyConditionSyntax inside, NamePatternSyntax name)
			{
				var left   = or.Operands[index - 1];
				var value  = Clip(Text(name.Span));
				var before = Before(or, index);
				var keyed  = Text(inside.KeySpan) + ": " + value;
				var head   = $"After 'or', a bare name takes the key of a single condition on its left, and '{Clip(Text(left.Span))}' is not one";

				string? parentheses = null;

				if (left is GroupExpressionSyntax group && EndsKeyed(group.Expression))
				{
					parentheses = $"drop the parentheses, '{before}{Clip(Text(group.Expression.Span))} or {value}'";
				}
				else if (left is AndExpressionSyntax and && EndsKeyed(and.Operands[and.Operands.Length - 1]))
				{
					var last = and.Operands[and.Operands.Length - 1];

					parentheses = $"put the parentheses where you mean them, '{before}{Clip(Text(TextSpan.FromBounds(and.Span.Start, last.Span.Start)))}({Clip(Text(last.Span))} or {value})'";
				}

				var chain = before + Clip(Text(left.Span));

				return parentheses is null
					? $"{head}: write the key, '{chain} or {keyed}'; for a method write 'method: {value}'."
					: $"{head}: {parentheses}, or write the key, '{chain} or {keyed}'; for a method write 'method: {value}'.";
			}

			/// <summary>A bare name that heads the operand after a key condition but is not all of it: <c>type: A or B and public</c>.</summary>
			string Inside(OrExpressionSyntax or, int index, KeyConditionSyntax inside, NamePatternSyntax name)
			{
				var operand = or.Operands[index];
				var value   = Clip(Text(name.Span));
				var chain   = Before(or, index) + Clip(Text(or.Operands[index - 1].Span));
				var keyed   = Text(inside.KeySpan) + ": " + value;
				var head    = "After 'or', a bare name takes the key on its left only as a whole operand";

				if (operand is AndExpressionSyntax and && Bare(and.Operands[0]) == name)
				{
					var rest   = Clip(Text(TextSpan.FromBounds(and.Operands[1].Span.Start, and.Span.End)));
					var paired = Paired(or, index, value);

					return paired is null
						? $"{head}: write the key, '{chain} or ({keyed} and {rest})'; for a method write 'method: {value}'."
						: $"{head}: put the parentheses where you mean them, '{paired} and {rest}', or write the key, '{chain} or ({keyed} and {rest})'; for a method write 'method: {value}'.";
				}

				if (operand is GroupExpressionSyntax { Expression: var only } && Bare(only) == name)
					return $"{head}: drop the parentheses, '{chain} or {value}', or write the key, '{chain} or ({keyed})'; for a method write 'method: {value}'.";

				var written = Text(operand.Span);
				var at      = name.Span.Start - operand.Span.Start;
				var withKey = Clip(written.Substring(0, at) + keyed + written.Substring(at + name.Span.Length));

				return $"{head}, and '{value}' stands inside '{Clip(written)}': write the key, '{chain} or {withKey}'; for a method write 'method: {value}'.";
			}

			/// <summary>
			/// The name joined in parentheses with the key condition it would take the key of: <c>(type: A or B)</c> after a
			/// single condition, <c>public and (type: A or B)</c> after an <c>and</c> that ends with one,
			/// <c>(type: A or B)</c> for a group that holds such a chain; <see langword="null"/> where no such spelling reads.
			/// </summary>
			string? Paired(OrExpressionSyntax or, int index, string value)
			{
				var left   = or.Operands[index - 1];
				var before = Before(or, index);

				if (Keyed(left) is { Key: not FilterKey.Method } single && Lends(single.Key))
					return $"({before}{Clip(Text(left.Span))} or {value})";

				if (left is GroupExpressionSyntax group && EndsKeyed(group.Expression))
					return $"({before}{Clip(Text(group.Expression.Span))} or {value})";

				if (left is AndExpressionSyntax and && EndsKeyed(and.Operands[and.Operands.Length - 1]))
				{
					var last = and.Operands[and.Operands.Length - 1];

					return $"{before}{Clip(Text(TextSpan.FromBounds(and.Span.Start, last.Span.Start)))}({Clip(Text(last.Span))} or {value})";
				}

				return null;
			}

			/// <summary>The chain before the left operand of operand <paramref name="index"/>, with the <c>or</c> after it; elided where it is long.</summary>
			string Before(OrExpressionSyntax or, int index)
			{
				if (index == 1)
					return "";

				var span = TextSpan.FromBounds(or.Operands[0].Span.Start, or.Operands[index - 1].Span.Start);

				return span.Length <= QuoteLength ? Text(span) : "… or ";
			}

			/// <summary>An expression that is, or whose chain ends with, a single key condition that lends.</summary>
			bool EndsKeyed(FilterExpressionSyntax expression)
			{
				if (expression is OrExpressionSyntax or)
					expression = or.Operands[or.Operands.Length - 1];

				return Keyed(expression) is { Key: not FilterKey.Method } condition && Lends(condition.Key);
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

		/// <summary>How much of the filter a message quotes at one place: a message stays short however long the filter.</summary>
		const int QuoteLength = 80;

		static string Clip(string quoted)
		{
			return quoted.Length <= QuoteLength ? quoted : quoted.Substring(0, QuoteLength / 2) + " … " + quoted.Substring(quoted.Length - QuoteLength / 2);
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
