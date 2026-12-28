using HshDetectionEngin;
using HshDetectionEngin.Face;
using HshDetectionEngin.Identity;
using HshDetectionEngin.Licensing;
using HshDetectionEngin.Palm;
using HshDetectionEngin.Plate;

namespace HshDetectionService;

// The recognition modules borrow a single identity store, which is owned here.
internal sealed class RecognitionModules : IDisposable
{
    private FaceDatabase? _faceDatabase;
    private IdentityDatabase? _identityDatabase;
    private FaceModule? _faceModule;
    private PalmDatabase? _palmDatabase;
    private PalmModule? _palmModule;
    private ProcessingRegistry? _registry;

    public FaceDatabase FaceDatabase => _faceDatabase ?? throw new InvalidOperationException("Identity database is not ready.");
    public IdentityDatabase IdentityDatabase => _identityDatabase ?? throw new InvalidOperationException("Identity database is not ready.");
    public FaceModule FaceModule => _faceModule ?? throw new InvalidOperationException("Face module is not ready.");
    public PalmDatabase PalmDatabase => _palmDatabase ?? throw new InvalidOperationException("Identity database is not ready.");
    public PalmModule PalmModule => _palmModule ?? throw new InvalidOperationException("Palm module is not ready.");
    public ProcessingRegistry ProcessingModules => _registry ?? throw new InvalidOperationException("Processing registry is not ready.");

    public void Initialize(ServicePaths paths, LicenseValidationResult license)
    {
        _identityDatabase = IdentityDatabase.Load(paths.IdentityDatabasePath, paths.FaceDatabasePath, paths.PalmDatabasePath);
        _faceDatabase = FaceDatabase.FromStore(_identityDatabase);
        _faceModule = new FaceModule(_faceDatabase, license);
        _palmDatabase = PalmDatabase.FromStore(_identityDatabase);
        _palmModule = new PalmModule(_palmDatabase, license);
        _registry = new ProcessingRegistry();
        _registry.Register(PlateModule.CreateRegistration(license));
        _registry.Register(_faceModule.CreateRegistration());
        _registry.Register(_palmModule.CreateRegistration());
    }

    public void Dispose() => _identityDatabase?.Dispose();
}
