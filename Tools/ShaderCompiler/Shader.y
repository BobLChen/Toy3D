%namespace Toy3D.Shaders.Compiler
%visibility internal
%partial
%YYSTYPE string
%token SHADER PROPERTIES DEFINES PASS VERTEX FRAGMENT BLOCK
%token ID TEXT NUMBER OP LAYOUT STORAGE QUALIFIER STRUCT PRECISION
%start document

%%

document
    : header properties PASS TEXT '{' VERTEX BLOCK FRAGMENT BLOCK '}' '}'
        { FinishShader($4, $7, $9); }
    | header '}'
    | declarations
    ;

header
    : SHADER TEXT '{' defines { Header = new($2, [], defines, "Forward", "main", "main") { DefineOptions = defineOptions }; }
    ;
properties
    : /* empty */
    | PROPERTIES '{' property_list '}'
    ;
property_list
    : /* empty */
    | property_list ID '(' TEXT ',' property_type ')' '=' value
        { AddProperty($2, $4, $6); }
    ;
property_type
    : ID
    | ID '(' number ',' number ')' { SetRange($1, $3, $5); $$ = $1; }
    ;
value
    : number { values.Add(Number($1)); }
    | '(' components ')'
    ;
components
    : number { values.Add(Number($1)); }
    | components ',' number { values.Add(Number($3)); }
    ;
number
    : NUMBER
    | '-' NUMBER { $$ = "-" + $2; }
    | '+' NUMBER { $$ = $2; }
    ;
defines
    : /* empty */
    | DEFINES '{' define_list '}'
    ;
define_list
    : /* empty */
    | define_list ID '=' number { AddDefine($2, $4); }
    | define_list ID '=' '[' choices ']' { AddOptions($2); }
    ;
choices
    : number { AddChoice($1); }
    | choices ',' number { AddChoice($3); }
    ;

// GLSL interface declarations. glslc checks expressions and executable statements.
declarations
    : /* empty */
    | declarations declaration
    ;
declaration
    : qualifiers ID ID array initializer more_variables ';' { Variable($2, $3, $4); }
    | qualifiers ID '{' members '}' instance ';' { Block($2, $6); }
    | qualifiers STRUCT ID '{' members '}' instance ';' { Block($3, $7); }
    | qualifiers ID ID '(' tokens ')' function_end { Function($2, $3); }
    | PRECISION QUALIFIER ID ';'
    | qualifiers ';' { ClearQualifiers(); }
    ;
function_end
    : ';'
    | '{' tokens '}'
    ;
qualifiers
    : /* empty */
    | qualifiers LAYOUT '(' layout_list ')'
    | qualifiers STORAGE { storage = $2; }
    | qualifiers QUALIFIER
    ;
layout_list
    : layout
    | layout_list ',' layout
    ;
layout
    : ID { Layout($1, null); }
    | ID '=' constant { Layout($1, $3); }
    ;
instance
    : /* empty */ { $$ = ""; }
    | ID array { $$ = $1; instanceArray = $2; }
    ;
members
    : /* empty */
    | members member_qualifiers ID ID array other_members ';'
        { Member($3, $4, $5); }
    ;
other_members
    : /* empty */
    | other_members ',' ID array { extra.Add(($3, $4)); }
    ;
member_qualifiers
    : /* empty */
    | member_qualifiers QUALIFIER
    | member_qualifiers LAYOUT '(' tokens ')'
    ;
array
    : /* empty */ { $$ = ""; }
    | array '[' ']' { $$ = $1 + "[]"; }
    | array '[' constant ']' { $$ = $1 + "[" + $3 + "]"; }
    ;
constant
    : atom
    | constant atom { $$ = Join($1, $2); }
    ;
atom
    : ID | NUMBER | '+' | '-' | OP
    | '(' constant ')' { $$ = "(" + $2 + ")"; }
    ;
more_variables
    : /* empty */
    | more_variables ',' ID array initializer { extra.Add(($3, $4)); }
    ;
initializer
    : /* empty */
    | '=' expression
    ;
expression
    : token
    | expression token
    ;
tokens
    : /* empty */
    | tokens token
    | tokens ','
    | tokens ';'
    ;
token
    : ID | NUMBER | OP | TEXT | '=' | '+' | '-' | QUALIFIER | STORAGE | STRUCT | LAYOUT
    | '(' tokens ')'
    | '[' tokens ']'
    | '{' tokens '}'
    ;

%%
