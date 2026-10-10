"""Convert BirdNET v2.4 TFLite -> ONNX.

BirdNET's mel front-end does RFFT -> Squeeze -> Cast(complex->float), and the
cast keeps only the real part. tf2onnx can't convert that chain, so this
rewriter replaces it with an exactly equivalent MatMul against a cosine table:
  Re(RFFT(x))[k] = sum_n x[n] * cos(2*pi*k*n/N)
"""
import sys
import numpy as np
import onnx
import tf2onnx


def rfft_real_rewriter(g, ops):
    for rfft in [n for n in ops if n.type in ("RFFT2D", "TFL_RFFT2D")]:
        expand = g.get_node_by_output(rfft.input[0])
        assert expand.type == "ExpandDims", expand.type
        squeeze = g.find_output_consumers(rfft.output[0])
        assert len(squeeze) == 1 and squeeze[0].type == "Squeeze"
        squeeze = squeeze[0]
        cast = g.find_output_consumers(squeeze.output[0])
        assert len(cast) == 1 and cast[0].type == "Cast"
        cast = cast[0]

        fft_len = int(g.get_node_by_output(rfft.input[1]).get_tensor_value()[-1])
        bins = fft_len // 2 + 1
        n = np.arange(fft_len)[:, None]
        k = np.arange(bins)[None, :]
        table = np.cos(2.0 * np.pi * ((n * k) % fft_len) / fft_len).astype(np.float32)
        const = g.make_const(tf2onnx.utils.make_name(rfft.name + "_costable"), table)

        frames = expand.input[0]  # [batch, frames, fft_len]
        mm = g.make_node("MatMul", [frames, const.output[0]],
                         op_name_scope=rfft.name)
        g.set_dtype(mm.output[0], onnx.TensorProto.FLOAT)
        g.replace_all_inputs(cast.output[0], mm.output[0], ops=None)
        for node in (cast, squeeze, rfft):
            g.remove_node(node.name)
        if not g.find_output_consumers(expand.output[0]):
            g.remove_node(expand.name)
        print(f"rewrote {rfft.name}: fft_len={fft_len}, bins={bins}")
    return g.get_nodes()


src, dst = sys.argv[1], sys.argv[2]
tf2onnx.convert.from_tflite(src, opset=17, custom_rewriter=[rfft_real_rewriter], output_path=dst)
print("saved", dst)
