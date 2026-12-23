package consumer

import Probe.Widget

fun read(widget: Widget) = widget.WriteOnly
fun update(widget: Widget) { widget.WriteOnly++ }
fun reference(widget: Widget) = widget::WriteOnly
