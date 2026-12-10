// Licensed under the Mozilla Public License 2.0.
using System.Text;

namespace AstroHub.Equipment.Indi;

/// <summary>
/// Splits the INDI character stream into complete top-level XML elements as soon as their end
/// tag arrives. A standard XmlReader needs look-ahead past the end tag, which would delay each
/// message (and an image BLOB) until the driver sends the next one.
/// </summary>
public sealed class IndiFrameSplitter
{
    private readonly StringBuilder _current = new();
    private int _depth;
    private bool _inTag, _inQuote, _closingTag, _skipTag;
    private char _quote, _prev;
    private int _tagStart;

    public IEnumerable<string> Feed(ReadOnlyMemory<char> chunk)
    {
        var results = new List<string>();
        var span = chunk.Span;
        for (var i = 0; i < span.Length; i++)
        {
            var c = span[i];
            if (_depth == 0 && !_inTag && c != '<')
            {
                _prev = c;
                continue; // whitespace between elements
            }
            _current.Append(c);

            if (_inTag)
            {
                if (_inQuote)
                {
                    if (c == _quote) _inQuote = false;
                }
                else if (c is '"' or '\'')
                {
                    _inQuote = true; _quote = c;
                }
                else if (c == '>')
                {
                    _inTag = false;
                    var selfClosing = _prev == '/';
                    if (_skipTag)
                    {
                        if (_depth == 0) _current.Clear();
                    }
                    else if (_closingTag) _depth--;
                    else if (!selfClosing) _depth++;

                    if (!_skipTag && _depth == 0 && _current.Length > 0)
                    {
                        results.Add(_current.ToString());
                        _current.Clear();
                    }
                }
                else if (_current.Length - _tagStart == 2)
                {
                    // second character of the tag decides its nature
                    _closingTag = c == '/';
                    _skipTag = c is '?' or '!';
                }
            }
            else if (c == '<')
            {
                _inTag = true; _closingTag = false; _skipTag = false;
                _tagStart = _current.Length - 1;
            }
            _prev = c;
        }
        return results;
    }
}
