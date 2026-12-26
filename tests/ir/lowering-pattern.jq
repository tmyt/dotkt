# Assertions describe semantic children, not JSON property order. Complete arrays retain exact length/order;
# {"$prefix":[...]} describes an operand-vector prefix; {"$any":true} requires a field's presence only.
def ir_matches($pattern):
  . as $actual |
  if ($pattern | type) == "object" then
    if $pattern == {"$any":true} then true
    elif ($pattern | keys) == ["$prefix"] then
      ($actual | type) == "array" and ($actual | length) >= ($pattern["$prefix"] | length)
      and all(range(0; $pattern["$prefix"] | length); . as $i | $actual[$i] | ir_matches($pattern["$prefix"][$i]))
    else
      ($actual | type) == "object"
      and all($pattern | keys[]; . as $key | ($actual | has($key)) and ($actual[$key] | ir_matches($pattern[$key])))
    end
  elif ($pattern | type) == "array" then
    ($actual | type) == "array" and ($actual | length) == ($pattern | length)
    and all(range(0; $pattern | length); . as $i | $actual[$i] | ir_matches($pattern[$i]))
  else $actual == $pattern
  end;

def ir_arg($index): {"k":"local","operand":{"kind":"argument","index":$index}};
def ir_local($slot): {"k":"local","operand":{"kind":"local","index":$slot}};

# Inspect the selected call with its actual staged operand initializers. Limit
# substitution to immutable temporaries declared in this very value block.
def ir_call_operands:
  if .k == "callInstance" then .
  elif .k == "valueBlock" and .result.k == "callInstance" then
    . as $block | INDEX(.stmts[] | select(.k=="var" and has("init")); .slot | tostring) as $locals |
    def operand: if .k=="local" and .operand.kind=="local" then
      .operand as $selected | $locals[$selected.index | tostring] as $decl |
      if $decl != null and all(($block.stmts[], $block.result) | .. | objects;
          (.k!="setLocal" or .operand!=$selected) and (.k!="byrefOf" or .inner.operand!=$selected))
      then $decl.init else . end
      else . end;
    .result | .recv |= operand | .args |= map(operand)
  else empty end;
