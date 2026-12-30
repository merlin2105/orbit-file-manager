// Small Open CASCADE adapter. Writes binary STL to stdout for the Orbit preview.
#include <BRepBndLib.hxx>
#include <BRepMesh_IncrementalMesh.hxx>
#include <BRep_Builder.hxx>
#include <BRep_Tool.hxx>
#include <Bnd_Box.hxx>
#include <Interface_HGraph.hxx>
#include <Interface_Protocol.hxx>
#include <Message.hxx>
#include <Message_Messenger.hxx>
#include <Poly_Triangulation.hxx>
#include <STEPControl_Reader.hxx>
#include <ShapeFix_Shape.hxx>
#include <StepBasic_ProductDefinition.hxx>
#include <StepData_Protocol.hxx>
#include <StepData_StepModel.hxx>
#include <StepFile_Read.hxx>
#include <StepRepr_NextAssemblyUsageOccurrence.hxx>
#include <TopExp_Explorer.hxx>
#include <TopoDS.hxx>
#include <TopoDS_Compound.hxx>
#include <Transfer_ActorOfTransientProcess.hxx>
#include <Transfer_TransientProcess.hxx>
#include <XSControl_TransferReader.hxx>
#include <XSControl_WorkSession.hxx>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <set>
#include <string>
#include <vector>

struct FaceMesh
{
    Handle(Poly_Triangulation) mesh;
    TopLoc_Location location;
    bool reversed;
};

// STEPControl_Reader::ReadFile verifies every entity of the model before transferring it. On large
// files that check can take minutes. Parse and transfer directly instead, using a plain graph.
static TopoDS_Shape ReadLargeStep(const char* path)
{
    STEPControl_Reader reader;
    auto protocol = Handle(StepData_Protocol)::DownCast(reader.WS()->Protocol());
    if (protocol.IsNull()) return {};
    Handle(StepData_StepModel) model = new StepData_StepModel;
    if (StepFile_Read(path, nullptr, model, protocol) != 0) return {};

    Handle(XSControl_TransferReader) transfer = new XSControl_TransferReader();
    transfer->SetController(reader.WS()->NormAdaptor());
    transfer->SetModel(model);
    if (transfer->Actor().IsNull() || !transfer->BeginTransfer()) return {};
    Handle(Interface_Protocol) ip = protocol;
    Handle(Interface_HGraph) graph = new Interface_HGraph(model, ip);
    transfer->TransientProcess()->SetGraph(graph);

    // Child product definitions are placed by the assembly root, so only top-level ones are roots.
    std::set<const Standard_Transient*> children;
    std::vector<Handle(Standard_Transient)> roots;
    for (int i = 1; i <= model->NbEntities(); ++i)
    {
        auto entity = model->Value(i);
        if (entity.IsNull()) continue;
        if (Handle(StepRepr_NextAssemblyUsageOccurrence) occurrence =
                Handle(StepRepr_NextAssemblyUsageOccurrence)::DownCast(entity))
        {
            if (!occurrence->RelatedProductDefinition().IsNull())
                children.insert(occurrence->RelatedProductDefinition().get());
        }
        else if (Handle(StepBasic_ProductDefinition) product =
                     Handle(StepBasic_ProductDefinition)::DownCast(entity))
        {
            roots.push_back(product);
        }
    }
    roots.erase(std::remove_if(roots.begin(), roots.end(),
        [&](const Handle(Standard_Transient)& e) { return children.find(e.get()) != children.end(); }), roots.end());
    if (roots.empty())
    {
        // Files without product structure: take the solids themselves.
        for (int i = 1; i <= model->NbEntities(); ++i)
        {
            auto entity = model->Value(i);
            if (entity.IsNull()) continue;
            const std::string type = entity->DynamicType()->Name();
            if (type == "StepShape_ManifoldSolidBrep" || type == "StepShape_FacetedBrep")
                roots.push_back(entity);
        }
    }

    BRep_Builder builder;
    TopoDS_Compound compound;
    builder.MakeCompound(compound);
    for (const auto& root : roots)
    {
        transfer->TransferOne(root, Standard_True);
        TopoDS_Shape shape = transfer->ShapeResult(root);
        if (shape.IsNull()) continue;
        // Faces transferred without 2D pcurves cannot be meshed; ShapeFix derives them.
        ShapeFix_Shape fixer(shape);
        fixer.SetPrecision(1e-6);
        fixer.Perform();
        if (!fixer.Shape().IsNull()) builder.Add(compound, fixer.Shape());
    }
    return compound;
}

int main(int argc, char** argv)
{
    if (argc != 2) return 2;
    try
    {
        // Reserve stdout for the binary mesh, including when the STEP reader warns.
        Message::DefaultMessenger()->ChangePrinters().Clear();
        TopoDS_Shape shape;
        std::FILE* file = std::fopen(argv[1], "rb");
        if (!file) return 1;
        std::fseek(file, 0, SEEK_END);
        const long size = std::ftell(file);
        std::fclose(file);
        if (size > 4L * 1024 * 1024)
        {
            shape = ReadLargeStep(argv[1]);
        }
        else
        {
            STEPControl_Reader reader;
            if (reader.ReadFile(argv[1]) == IFSelect_RetDone && reader.TransferRoots() != 0)
                shape = reader.OneShape();
        }
        if (shape.IsNull()) return 1;

        Bnd_Box bounds;
        BRepBndLib::Add(shape, bounds);
        if (bounds.IsVoid() || bounds.IsOpen()) return 1;
        double x0, y0, z0, x1, y1, z1;
        bounds.Get(x0, y0, z0, x1, y1, z1);
        const double span = std::max({x1 - x0, y1 - y0, z1 - z0});
        if (!std::isfinite(span) || span <= 0) return 1;

        BRepMesh_IncrementalMesh mesh(shape, std::max(span * 0.001, 1e-6), false, 0.35, true);
        std::vector<FaceMesh> faces;
        uint64_t triangleCount = 0;
        for (TopExp_Explorer explorer(shape, TopAbs_FACE); explorer.More(); explorer.Next())
        {
            const auto& face = TopoDS::Face(explorer.Current());
            TopLoc_Location location;
            auto triangulation = BRep_Tool::Triangulation(face, location);
            if (triangulation.IsNull()) continue;
            triangleCount += triangulation->NbTriangles();
            faces.push_back({triangulation, location, face.Orientation() == TopAbs_REVERSED});
        }
        if (triangleCount == 0) return 1;

        // A representative sample keeps large assemblies within the preview budget.
        const uint64_t stride = (triangleCount + 249999) / 250000;
        const uint32_t outputCount = (triangleCount + stride - 1) / stride;
        const std::array<char, 80> header{};
        std::fwrite(header.data(), 1, header.size(), stdout);
        std::fwrite(&outputCount, sizeof(outputCount), 1, stdout);
        uint64_t index = 0;
        for (const auto& f : faces)
        {
            auto transform = f.location.Transformation();
            for (int i = 1; i <= f.mesh->NbTriangles(); ++i, ++index)
            {
                if (index % stride != 0) continue;
                int a, b, c;
                f.mesh->Triangle(i).Get(a, b, c);
                if (f.reversed) std::swap(b, c);
                std::array<float, 12> record{};
                int offset = 3;
                for (int node : {a, b, c})
                {
                    const auto p = f.mesh->Node(node).Transformed(transform);
                    record[offset++] = static_cast<float>(p.X());
                    record[offset++] = static_cast<float>(p.Y());
                    record[offset++] = static_cast<float>(p.Z());
                }
                const uint16_t attributes = 0;
                std::fwrite(record.data(), sizeof(float), record.size(), stdout);
                std::fwrite(&attributes, sizeof(attributes), 1, stdout);
            }
        }
        return std::fflush(stdout) == 0 && !std::ferror(stdout) ? 0 : 1;
    }
    catch (...) { return 1; }
}
