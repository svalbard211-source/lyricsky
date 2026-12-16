import numpy as np, torch, onnx, sys
from onnx import numpy_helper, helper, TensorProto
import os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from unet import load,UNet
W=load(sys.argv[1] if len(sys.argv) > 1 else None); vn=UNet(W,0)
class Act(torch.nn.Module):
    def __init__(s,n): super().__init__(); s.n=n
    def forward(s,x):                       # x : [1,2,T,1024] amplitudes du mélange
        v=s.n(x)
        ev=(v*v).sum((1,3)); ex=(x*x).sum((1,3))
        return torch.stack([ev,ex],-1)[0]   # [T,2] : énergie de la voix, énergie totale
m=Act(vn)
x=torch.rand(1,2,256,1024)
torch.onnx.export(m,x,'voix32.onnx',input_names=['mag'],output_names=['e'],dynamic_axes={'mag':{2:'T'},'e':{0:'T'}},opset_version=17,dynamo=False)
md=onnx.load('voix32.onnx')
g=md.graph
new_init=[]; casts=[]
for init in list(g.initializer):
    a=numpy_helper.to_array(init)
    if a.dtype==np.float32 and a.size>64:
        h=numpy_helper.from_array(a.astype(np.float16),init.name+'_h')
        new_init.append(h)
        casts.append(helper.make_node('Cast',[init.name+'_h'],[init.name],to=TensorProto.FLOAT))
    else: new_init.append(init)
del g.initializer[:]; g.initializer.extend(new_init)
nodes=list(g.node); del g.node[:]; g.node.extend(casts+nodes)
onnx.save(md,'vocals.onnx')
print(os.path.getsize('voix32.onnx'),os.path.getsize('vocals.onnx'))
