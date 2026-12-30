using SkiaSharp;

internal static class ModelFixture
{
    // Two material slots, a shared mesh, a property unknown to the renderer and a generic image name.
    public static string Create(string folder)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "panel.fbx");
        File.WriteAllText(path, Text);
        Image(folder, "paint.png", SKColors.Red);
        Image(folder, "detail.png", new SKColor(128, 128, 255));
        return path;
    }

    // A real bone controls the top edge. A two-key blend channel raises the lower edge independently.
    public static string Rig(string folder)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "rig.fbx");
        var file = Text.Replace("C: \"OO\",100,201", "")
            .Replace("502,201,", "502,602,")
            .Replace("a: 3,5", "a: 0,0.5")
            .Replace("Objects: {", """
                Objects: {
                    Model: 602, "Model::Upper", "LimbNode" {
                        Version: 232
                        Properties70: {
                            P: "Lcl Translation", "Lcl Translation", "", "A", 0,0,0
                        }
                    }
                    NodeAttribute: 603, "NodeAttribute::Upper", "LimbNode" { TypeFlags: "Skeleton" }
                    Deformer: 600, "Deformer::Skin", "Skin" { Version: 101 }
                    Deformer: 601, "SubDeformer::Upper", "Cluster" {
                        Version: 100
                        Indexes: *2 { a: 2,3 }
                        Weights: *2 { a: 1,1 }
                        Transform: *16 { a: 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1 }
                        TransformLink: *16 { a: 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1 }
                    }
                    Deformer: 610, "Deformer::Blend", "BlendShape" { Version: 100 }
                    Deformer: 611, "SubDeformer::Raise", "BlendShapeChannel" {
                        Version: 100
                        DeformPercent: 0
                        FullWeights: *2 { a: 50,100 }
                        Properties70: {
                            P: "DeformPercent", "Number", "", "A",0
                        }
                    }
                    Geometry: 612, "Geometry::Half", "Shape" {
                        Indexes: *2 { a: 0,1 }
                        Vertices: *6 { a: 0,0.1,0, 0,0.1,0 }
                    }
                    Geometry: 613, "Geometry::Full", "Shape" {
                        Indexes: *2 { a: 0,1 }
                        Vertices: *6 { a: 0,0.4,0, 0,0.4,0 }
                    }
                    AnimationCurveNode: 620, "AnimCurveNode::DeformPercent", "" {
                        Properties70: {
                            P: "d|DeformPercent", "Number", "", "A",0
                        }
                    }
                    AnimationCurve: 621, "AnimCurve::DeformPercent", "" {
                        KeyVer: 4009
                        KeyTime: *2 { a: 0,46186158000 }
                        KeyValueFloat: *2 { a: 0,100 }
                        KeyAttrFlags: *1 { a: 4 }
                        KeyAttrDataFloat: *4 { a: 0,0,0,0 }
                        KeyAttrRefCount: *1 { a: 2 }
                    }
                """)
            .Replace("Connections: {", """
                Connections: {
                    C: "OO",602,0
                    C: "OO",603,602
                    C: "OO",602,601
                    C: "OO",601,600
                    C: "OO",600,100
                    C: "OO",610,100
                    C: "OO",611,610
                    C: "OO",612,611
                    C: "OO",613,611
                    C: "OO",620,501
                    C: "OP",620,611,"DeformPercent"
                    C: "OP",621,620,"d|DeformPercent"
                """);
        File.WriteAllText(path, file);
        return path;
    }

    public static void Image(string folder, string name, SKColor color)
    {
        using var image = new SKBitmap(13, 9);
        image.Erase(color);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(folder, name), png.ToArray());
    }

    public const string Text = """
        ; FBX 7.4.0 project file
        FBXHeaderExtension: {
            FBXHeaderVersion: 1003
            FBXVersion: 7400
        }
        GlobalSettings: {
            Version: 1000
            Properties70: {
                P: "UpAxis", "int", "Integer", "",1
                P: "UpAxisSign", "int", "Integer", "",1
                P: "FrontAxis", "int", "Integer", "",2
                P: "FrontAxisSign", "int", "Integer", "",-1
                P: "CoordAxis", "int", "Integer", "",0
                P: "CoordAxisSign", "int", "Integer", "",1
                P: "UnitScaleFactor", "double", "Number", "",100
            }
        }
        Objects: {
            Geometry: 100, "Geometry::Panel", "Mesh" {
                Vertices: *12 { a: -0.8,-0.8,0, 0.8,-0.8,0, 0.8,0.8,0, -0.8,0.8,0 }
                PolygonVertexIndex: *6 { a: 0,1,-3, 2,3,-1 }
                LayerElementUV: 0 {
                    Name: "uv0"
                    MappingInformationType: "ByPolygonVertex"
                    ReferenceInformationType: "IndexToDirect"
                    UV: *8 { a: 0,0, 1,0, 1,1, 0,1 }
                    UVIndex: *6 { a: 0,1,2,2,3,0 }
                }
                LayerElementMaterial: 0 {
                    MappingInformationType: "ByPolygon"
                    ReferenceInformationType: "IndexToDirect"
                    Materials: *2 { a: 0,1 }
                }
                Layer: 0 {
                    LayerElement: { Type: "LayerElementUV" TypedIndex: 0 }
                    LayerElement: { Type: "LayerElementMaterial" TypedIndex: 0 }
                }
                VendorArray: *12 { a: 0,1,2,3,4,5,6,7,8,9,10,11 }
                VendorField: "custom payload", 9223372036854775000, 0.125
            }
            Model: 200, "Model::Front", "Mesh" {
                Version: 232
            }
            Model: 201, "Model::Other", "Mesh" {
                Version: 232
                Properties70: {
                    P: "Lcl Translation", "Lcl Translation", "", "A", 3,0,0
                }
            }
            Material: 300, "Material::Paint", "" {
                Version: 102
                ShadingModel: "phong"
                Properties70: {
                    P: "DiffuseColor", "Color", "", "A",1,1,1
                    P: "DiffuseFactor", "Number", "", "A",1
                }
            }
            Material: 301, "Material::Blue", "" {
                Version: 102
                ShadingModel: "phong"
                Properties70: {
                    P: "DiffuseColor", "Color", "", "A",0,0,1
                    P: "DiffuseFactor", "Number", "", "A",1
                }
            }
            AnimationStack: 500, "AnimStack::Move", "" {
                Properties70: {
                    P: "LocalStart", "KTime", "Time", "",0
                    P: "LocalStop", "KTime", "Time", "",46186158000
                }
            }
            AnimationLayer: 501, "AnimLayer::Base", "" {}
            AnimationCurveNode: 502, "AnimCurveNode::T", "" {
                Properties70: {
                    P: "d|X", "Number", "", "A",3
                    P: "d|Y", "Number", "", "A",0
                    P: "d|Z", "Number", "", "A",0
                }
            }
            AnimationCurve: 503, "AnimCurve::X", "" {
                Default: 3
                KeyVer: 4009
                KeyTime: *2 { a: 0,46186158000 }
                KeyValueFloat: *2 { a: 3,5 }
                KeyAttrFlags: *1 { a: 4 }
                KeyAttrDataFloat: *4 { a: 0,0,0,0 }
                KeyAttrRefCount: *1 { a: 2 }
            }
            Texture: 400, "Texture::Paint", "" {
                Type: "TextureVideoClip"
                FileName: "paint.png"
                RelativeFilename: "paint.png"
            }
            Texture: 401, "Texture::Normal", "" {
                Type: "TextureVideoClip"
                FileName: "detail.png"
                RelativeFilename: "detail.png"
            }
        }
        Connections: {
            C: "OO",200,0
            C: "OO",201,0
            C: "OO",100,200
            C: "OO",100,201
            C: "OO",300,200
            C: "OO",301,200
            C: "OO",301,201
            C: "OO",300,201
            C: "OO",501,500
            C: "OO",502,501
            C: "OP",502,201,"Lcl Translation"
            C: "OP",503,502,"d|X"
            C: "OP",400,300,"DiffuseColor"
            C: "OP",401,300,"NormalMap"
        }
        """;
}
