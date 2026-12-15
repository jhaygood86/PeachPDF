# Any new path that writes a color stream with an `/SMask` must call `AlphaBleed`

PDF viewers filter color and soft mask separately. Black stored under alpha-0 pixels shows as a grey frame around the
image's transparent edges (measured in PDFium: darkest pixel 32 on white, where 0 is expected). It happens with
`/Interpolate false` too once an image is reduced. A test that compares embedded pixels exactly must ignore color where
alpha is 0.
