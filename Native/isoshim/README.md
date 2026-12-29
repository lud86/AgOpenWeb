# isoshim

The engine of the ISOBUS terminal of this fork: the native library of
[SharpIsoTerm](https://github.com/chriskinal/SharpIsoTerm) at commit 24cf036 (MIT, see `LICENSE`), the one AgOpenWeb uses,
with four additions from the AgOpenGPS version of this fork: the terminal's own acknowledge key (ACK), a message when an
implement's screens are refused, stop loading or go away, joysticks (AUX-N), and a NAME that leaves its address to a
tractor's or an implement's own console.

SharpIsoTerm's C# stays as it is: the interface is the same, with two functions more. `Tests/ludo/moteur_vt.sh` builds this
library and puts it in the package that the build uses; without it AgOpenWeb runs with SharpIsoTerm's own library, and
these additions are missing.
