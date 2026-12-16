import numpy as np, torch, torch.nn.functional as F
def load(ck=None):
    # checkpoint Spleeter 2stems décompressé (dossier contenant « checkpoint » et « model.* ») ;
    # chemin passé en argument ou par la variable SPLEETER_2STEMS
    import os
    ck = ck or os.environ.get('SPLEETER_2STEMS', '2stems/model')
    import tensorflow as tf
    r=tf.train.load_checkpoint(ck)
    return {k:r.get_tensor(k) for k in r.get_variable_to_shape_map()}
def name(base,i): return base if i==0 else f'{base}_{i}'
class UNet(torch.nn.Module):
    def __init__(s,W,inst=0):
        super().__init__()
        c0=inst*7; t0=inst*6; b0=inst*12
        T=lambda a: torch.tensor(np.ascontiguousarray(a),dtype=torch.float32)
        s.conv=[(T(W[name('conv2d',c0+i)+'/kernel'].transpose(3,2,0,1)),T(W[name('conv2d',c0+i)+'/bias'])) for i in range(6)]
        s.last=(T(W[name('conv2d',c0+6)+'/kernel'].transpose(3,2,0,1)),T(W[name('conv2d',c0+6)+'/bias']))
        s.dec=[(T(W[name('conv2d_transpose',t0+i)+'/kernel'].transpose(3,2,0,1)),T(W[name('conv2d_transpose',t0+i)+'/bias'])) for i in range(6)]
        # torch ConvTranspose2d weight: [in,out,kh,kw]; TF [kh,kw,out,in] -> transpose(3,2,0,1) gives [in,out,kh,kw]
        def bn(i):
            n=name('batch_normalization',b0+i)
            g,b,m,v=[W[n+'/'+x] for x in ('gamma','beta','moving_mean','moving_variance')]
            sc=g/np.sqrt(v+1e-3); return T(sc),T(b-m*sc)
        s.bn=[bn(i) for i in range(12)]
    def forward(s,x):   # x: [N,2,T,F]
        def B(y,i): sc,sh=s.bn[i]; return y*sc[None,:,None,None]+sh[None,:,None,None]
        convs=[]; h=x
        for i,(w,b) in enumerate(s.conv):
            c=F.conv2d(F.pad(h,(1,2,1,2)),w,b,stride=2); convs.append(c)
            h=F.leaky_relu(B(c,i),.2)
        h=convs[5]
        for i,(w,b) in enumerate(s.dec):
            n=h.shape[2]; m=h.shape[3]
            u=F.conv_transpose2d(h,w,b,stride=2)[:,:,1:1+2*n,1:1+2*m]
            u=B(F.relu(u),6+i)
            h=torch.cat([convs[4-i],u],1) if i<5 else u
        w,b=s.last
        m=torch.sigmoid(F.conv2d(F.pad(h,(3,3,3,3)),w,b,dilation=2))
        return m*x
