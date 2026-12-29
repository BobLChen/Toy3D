%namespace Toy3D.Shaders.Compiler
%visibility internal

Identifier  [A-Za-z_][A-Za-z_0-9]*
Number      (0[xX][0-9a-fA-F]+|([0-9]+(\.[0-9]*)?|\.[0-9]+)([eE][+\-]?[0-9]+)?)[uUfF]?
String      \"([^\"\\\r\n]|\\[\"\\])*\"
Comment     "/*"([^*]|\*+[^*/])*\*+"/"

%%

[ \t\r\n\f]+        { }
"//"[^\r\n]*        { }
{Comment}           { }
"/*"                { Fail("Unterminated block comment."); }
"#"[^\r\n]*         { Directive(yytext); }
{String}            { yylval = System.Text.Json.JsonSerializer.Deserialize<string>(yytext); return (int)Tokens.TEXT; }
{Identifier}        { yylval = yytext; return IdentifierToken(yytext); }
{Number}            { yylval = yytext; return (int)Tokens.NUMBER; }
"{"                 { if (stagePending) return StageBlock(); yylval = yytext; return '{'; }
[}()\[\],;=+\-]     { yylval = yytext; return yytext[0]; }
.                   { yylval = yytext; return (int)Tokens.OP; }
<<EOF>>             { return (int)Tokens.EOF; }

%%
